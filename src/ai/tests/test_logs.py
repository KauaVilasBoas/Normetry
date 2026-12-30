"""No document text, quote, title, file name, question or answer in a log record or a span (#111),
and no delegated token, tool argument or tool result (#275).

One document carries a marker name in its title, its file name (the blob path) and its text. It
goes through the document consumer (`consumer.handle`, the real `DocumentWorker` and parsing
subprocess), a chat turn over the real app (real retrieval with fake models, a claim model that
quotes it, the question being its text) and the inspection consumer (`inspections.handle`, the
real `InspectionWorker`, a judge that quotes it). A second chat turn reads records through the
core's tools (`fakes.FakeCore`, the real MCP client): the marker is in a tool's argument and in its
result, one call fails, and the delegated token is a marker of its own. A third proposes an
action whose pending action holds the marker (#277). A fourth asks which record an action is for:
the marker is in a candidate's title, which is shown live and not stored, and in an argument
(#278). Every log record is
captured at DEBUG and every span in an in-memory exporter, through the app's own
`telemetry.instrument`. The marker must reach the answer, the shown data and the findings, and
neither marker any of the records or spans.
"""

import hashlib
import json
import logging
import re
from collections.abc import AsyncGenerator
from dataclasses import replace
from typing import Any
from uuid import uuid4
from xml.sax.saxutils import unescape

import anyio
import pytest
from conftest import TOKEN
from fakes import (
    EchoJudge,
    FakeBroker,
    FakeContainer,
    FakeCore,
    FakeEmbedder,
    FakePlanner,
    FakeReranker,
)
from fastapi.testclient import TestClient
from opentelemetry.sdk.trace import TracerProvider
from opentelemetry.sdk.trace.export import SimpleSpanProcessor
from opentelemetry.sdk.trace.export.in_memory_span_exporter import InMemorySpanExporter
from sqlalchemy import Engine
from test_database import ANSWERED, CHAT_SETTINGS, ChatApi, Person
from test_inspection_graph import ITEMS, SETTINGS, stub_regulation

from normetry_ai import telemetry
from normetry_ai.api import create_app
from normetry_ai.api.conversations import get_retriever
from normetry_ai.ingestion.documents import BlobStore, DocumentWorker
from normetry_ai.ingestion.normalize import normalize_text
from normetry_ai.ingestion.parsers import TXT
from normetry_ai.inspection.worker import InspectionWorker
from normetry_ai.messaging import consumer, inspections
from normetry_ai.messaging.contracts import (
    DocumentUploaded,
    InspectionCompleted,
    InspectionRequested,
    envelope,
)
from normetry_ai.retrieval.hybrid import Retriever
from normetry_ai.settings import InspectionSettings, RetrievalSettings, Settings

pytestmark = pytest.mark.integration

MARKER = "Zephyrine Quolmsby"
# The document's text, and the question word for word, so the fake re-ranker scores it 1.0.
TEXT = f"{MARKER} checks the walk in cooler every morning and writes the reading in the log."
# The delegated token of the tools turn: a credential, so no record or span may hold it.
DELEGATED = "eyJhbGciOiJIUzI1NiJ9.Wobblethwaite.signature"
_EXCERPT = re.compile(r'<excerpt id="(E\d+)" [^\n]*>\n(.*?)\n</excerpt>', re.DOTALL)


class QuotingClaims:
    """A ClaimModel whose claims repeat the first six words of each excerpt and cite them."""

    async def stream_claims(self, system: str, user: str) -> AsyncGenerator[Any, None]:
        for excerpt_id, content in _EXCERPT.findall(user):
            quote = " ".join(normalize_text(unescape(content)).split()[:6])
            yield {"text": quote, "citations": [{"excerpt_id": excerpt_id, "quote": quote}]}
        yield ANSWERED


@pytest.fixture(scope="module")
def regulation(corpus: Engine) -> None:
    stub_regulation(corpus, ITEMS)


def test_the_marker_never_reaches_a_log_record_or_a_span(
    urls: dict[str, str],
    app_ai: Engine,
    regulation: None,
    caplog: pytest.LogCaptureFixture,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    # The app's telemetry, exporting to memory instead of OTLP, without a global provider.
    exporter, providers = InMemorySpanExporter(), list[TracerProvider]()
    monkeypatch.setenv("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector.invalid:4317")
    # Header capture switched on for every request header: the tokens must still be redacted.
    monkeypatch.setenv("OTEL_INSTRUMENTATION_HTTP_CAPTURE_HEADERS_SERVER_REQUEST", ".*")
    monkeypatch.setattr(telemetry, "OTLPSpanExporter", lambda: exporter)
    monkeypatch.setattr(telemetry, "BatchSpanProcessor", SimpleSpanProcessor)
    monkeypatch.setattr(telemetry.trace, "set_tracer_provider", providers.append)
    caplog.set_level(logging.DEBUG)
    settings = Settings(internal_token=TOKEN, database_url=urls["app_ai"], _env_file=None)
    caller = Person(uuid4(), "user-a", uuid4())

    with TestClient(create_app(settings, answer_settings=CHAT_SETTINGS)) as client:
        [provider] = providers
        tracer = provider.get_tracer(__name__)

        # Ingestion, as the document consumer handles an upload.
        document, version = uuid4(), uuid4()
        data = TEXT.encode()
        path = (
            f"tenants/{caller.tenant}/establishments/{caller.establishment}/documents/{document}"
            f"/{version}/{MARKER} cooler log.txt"
        )
        uploaded = DocumentUploaded(
            establishment_id=caller.establishment,
            document_id=document,
            version_id=version,
            version_number=1,
            blob_path=path,
            content_type=TXT,
            size=len(data),
            sha256=hashlib.sha256(data).hexdigest(),
            title=f"Cooler log kept by {MARKER}",
            document_type="Log",
        )
        documents = DocumentWorker(app_ai, FakeEmbedder(), BlobStore(FakeContainer({path: data})))
        broker = FakeBroker()
        body = envelope(caller.tenant, uploaded).model_dump_json().encode()
        with tracer.start_as_current_span("process ai.documents"):
            action = anyio.run(consumer.handle, body, 0, documents, broker.publish)
        assert (action, [kind for kind, _ in broker.sent]) == (
            "ack",
            ["DocumentIngestionStarted", "DocumentIndexed"],
        )

        # A chat turn whose question is the document's text, answered by quoting it.
        chat = ChatApi(client)
        chat.use(model=QuotingClaims())
        del client.app.dependency_overrides[get_retriever]
        client.app.state.retriever = Retriever(
            FakeEmbedder(), FakeReranker(), RetrievalSettings(_env_file=None)
        )
        conversation = chat.create(caller)
        events = chat.events(caller, conversation, TEXT)
        assert events[-1] == ("done", {})
        shown = [c for name, data in events if name == "claim" for c in data["citations"]]
        assert any(MARKER in c["quote"] and c["sourceType"] == "document" for c in shown)
        # Read back: the list's title is the question, the stored answer quotes the document.
        assert MARKER in chat.conversations(caller)[0]["title"]
        assert MARKER in chat.get(caller, conversation).text

        # A turn that reads records through the core's tools: the marker is in the argument the
        # planner passes and in what the tool returns, and a second call fails.
        def find_documents(query: str) -> str:
            return json.dumps([{"title": f"Cooler log kept by {query}"}])

        def broken() -> str:
            raise ValueError(f"{MARKER} is not allowed")

        core = FakeCore({"find_documents": find_documents, "list_logs": broken}, token=DELEGATED)
        planner = FakePlanner(("find_documents", {"query": MARKER}), ("list_logs", {}))
        chat.use(planner=planner, connect_tools=core.connect)
        events = chat.events(replace(caller, delegated_token=DELEGATED), conversation, TEXT)
        assert [name for name, _ in events] == ["data", "unavailable_data", "done"]
        assert MARKER in events[0][1]["result"][0]["title"]
        assert core.calls == [("find_documents", {"query": MARKER}), ("list_logs", {})]
        assert MARKER in chat.get(caller, conversation).text

        # A turn that proposes an action: the pending action the core returns carries the
        # marker in its title and details, and of it only the id leaves the service.
        proposed = {
            "id": str(uuid4()),
            "action": "start_inspection",
            "title": f"Start an inspection for {MARKER}",
            "details": [{"label": "Establishment", "value": MARKER}],
            "status": "Pending",
        }
        core = FakeCore(
            {"start_inspection": json.dumps(proposed)},
            actions=("start_inspection",),
            token=DELEGATED,
        )
        chat.use(planner=FakePlanner(("start_inspection", {})), connect_tools=core.connect)
        events = chat.events(replace(caller, delegated_token=DELEGATED), conversation, TEXT)
        assert events == [
            (
                "proposal",
                {"id": proposed["id"], "tool": "start_inspection", "title": "Start inspection"},
            ),
            ("done", {}),
        ]

        # A turn whose action needs a target (#278): the marker is in a candidate's title and in
        # the reason the planner passes. The resolver reads the title and fails, and the user is
        # shown it.
        def review_finding(
            decision: str,
            note: str | None = None,
            findingId: str | None = None,  # noqa: N803
        ) -> str:
            candidate = {"id": str(uuid4()), "title": f"Sink used by {MARKER}"}
            return json.dumps(
                {"needsTarget": True, "argument": "findingId", "candidates": [candidate]}
            )

        core = FakeCore(
            {"review_finding": review_finding}, actions=("review_finding",), token=DELEGATED
        )
        rejection = {"decision": "reject", "note": f"{MARKER} fixed it"}
        planner = FakePlanner(("review_finding", rejection), choose_fail=True)
        chat.use(planner=planner, connect_tools=core.connect)
        events = chat.events(replace(caller, delegated_token=DELEGATED), conversation, TEXT)
        asked = {
            "tool": "review_finding",
            "title": "Review finding",
            "candidates": [{"title": f"Sink used by {MARKER}"}],
        }
        assert events == [("needs_target", asked), ("done", {})]
        assert core.calls == [("review_finding", rejection)]
        assert MARKER in planner.resolved[0][1]
        # The title was shown once, live. The stored answer holds the count and no title.
        last = chat.get(caller, conversation).json()["messages"][-1]
        assert last["parts"] == [
            {
                "type": "needs_target",
                "tool": "review_finding",
                "title": "Review finding",
                "count": 1,
            }
        ]

        # An inspection of the establishment, as the inspection consumer handles a request.
        inspector = InspectionWorker(
            app_ai,
            FakeEmbedder(),
            FakeReranker(),
            EchoJudge(),
            answers=SETTINGS,
            retrieval=RetrievalSettings(_env_file=None),
            inspection=InspectionSettings(_env_file=None),
        )
        request = InspectionRequested(
            establishment_id=caller.establishment,
            inspection_id=uuid4(),
            jurisdiction="US",
            establishment_type="Restaurant",
            token_ceiling=300_000,
            requested_by=caller.user,
        )
        broker = FakeBroker()
        body = envelope(caller.tenant, request).model_dump_json().encode()
        with tracer.start_as_current_span("process ai.inspections"):
            action = anyio.run(inspections.handle, body, 0, inspector, broker.publish)
        assert action == "ack"
        completed = broker.sent[-1][1]
        assert isinstance(completed, InspectionCompleted)
        quotes = [c.quote for f in completed.findings for c in f.evidence_citations]
        assert any(MARKER in quote for quote in quotes)

    spans = exporter.get_finished_spans()
    # The app's request spans and both consumer spans were recorded, and logs were captured.
    assert {"process ai.documents", "process ai.inspections"} <= {span.name for span in spans}
    assert any(span.attributes.get("http.route") for span in spans)
    assert any(record.name.startswith("normetry_ai.") for record in caplog.records)
    # The chat's retrieval line names the tenant and establishment, as the other lines do.
    [retrieval] = [r for r in caplog.records if r.name == "normetry_ai.retrieval.hybrid"]
    assert retrieval.tenant_id == str(caller.tenant)
    assert f"establishment={caller.establishment}" in retrieval.getMessage()
    # The tools step logged its outcome and the failed call, by tool name and error type only.
    tool_lines = [r.getMessage() for r in caplog.records if r.name.endswith("conversations.tools")]
    assert any("Chat tool list_logs failed" in line for line in tool_lines)
    assert any(line.startswith("Chat tools: offered=") for line in tool_lines)
    assert "Chat resolver failed: ModelUnavailable" in tool_lines
    # Headers were captured (the tenant's is in a span), the delegated token's only redacted.
    captured = [dict(span.attributes) for span in spans]
    assert any(
        a.get("http.request.header.x_normetry_tenant_id") == (str(caller.tenant),) for a in captured
    )
    assert any(
        a.get("http.request.header.x_normetry_delegated_token") == ("[REDACTED]",) for a in captured
    )
    for secret in (MARKER, DELEGATED, TOKEN):
        leaking_spans = [span.name for span in spans if secret in span.to_json()]
        leaking_records = [
            f"{record.name}: {record.getMessage()}"
            for record in caplog.records
            if secret in record.getMessage() or secret in repr(vars(record))
        ]
        assert (leaking_spans, leaking_records) == ([], [])
        assert secret not in caplog.text
