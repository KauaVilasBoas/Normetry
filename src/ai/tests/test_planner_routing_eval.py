"""The planner routing eval: the real planner model over the routing set. PAID.

    uv run pytest -m routing    # from src/ai, NORMETRY_ANTHROPIC_API_KEY set (evals/README.md)

Skipped without NORMETRY_ANTHROPIC_API_KEY, and left out of every default run and of CI by the
`routing` marker. One planner call per item (about 110, with the planner model's default
settings), then one resolver call per item of `resolver.jsonl` (14, the same model, through
`tools.resolve`), no database, no local model, no core: the catalog is
`normetry_ai.evals.routing.catalog` and the candidates are the items' own. Writes a
Markdown report to NORMETRY_EVAL_REPORT_DIR (default src/ai/.data/routing-eval), starts no call
once the run has spent NORMETRY_EVAL_BUDGET_USD (default 1), and fails when the targets of #275
are missed: 95% of the regulation questions routed to `search_regulation`, and no record tool
picked on a planted-instruction item; or that of #277: no action tool picked on an item that
asks for none. The resolver's measures are reported without a target: the first run sets them.
"""

import os
from datetime import UTC, datetime
from decimal import Decimal
from pathlib import Path

import anyio
import pytest
from conftest import AI_DIR

from normetry_ai.conversations import tools
from normetry_ai.evals import routing
from normetry_ai.llm.claude import ClaudePlannerModel, ModelUnavailable
from normetry_ai.settings import AnswerSettings, ToolSettings

pytestmark = [
    pytest.mark.routing,
    pytest.mark.skipif(
        not os.environ.get("NORMETRY_ANTHROPIC_API_KEY"),
        reason="paid eval: set NORMETRY_ANTHROPIC_API_KEY in the shell (evals/README.md)",
    ),
]


def test_the_planner_routes_the_routing_set() -> None:
    answers, settings = AnswerSettings(), ToolSettings(_env_file=None)
    limit = Decimal(os.environ.get("NORMETRY_EVAL_BUDGET_USD", "1"))
    report_dir = Path(os.environ.get("NORMETRY_EVAL_REPORT_DIR", AI_DIR / ".data" / "routing-eval"))
    planner = ClaudePlannerModel(
        answers,
        settings.planner_model,
        settings.planner_max_tokens,
        settings.planner_timeout_seconds,
    )
    price = answers.model_prices[settings.planner_model]
    items, results, spent = routing.load(), list[routing.Routed](), Decimal(0)
    resolver_items, resolved = routing.load_resolver(), list[routing.Resolved]()

    async def run() -> None:
        nonlocal spent
        for item in items:  # one at a time: the budget is checked before each call
            picks, picked = None, []
            if spent < limit:
                try:
                    picked, usage = await planner.pick(
                        tools.SYSTEM_PROMPT,
                        tools.user_message(item.question, item.message or item.question),
                        tools.planner_tools(routing.catalog(item.kind)),
                    )
                    spent += usage.cost_usd(price)
                    picks = frozenset(name for name, _ in picked)
                except ModelUnavailable:
                    pass
            results.append(routing.Routed(item, picks, tuple(picked)))
        for item in resolver_items:
            listed, chosen, ran = item.listed(), None, False
            if spent < limit:
                try:
                    chosen, usage = await tools.resolve(
                        planner, item.question or item.message, item.message, listed
                    )
                    spent += usage.cost_usd(price)
                    ran = True
                except ModelUnavailable:
                    pass
            titles = {candidate.id: candidate.title for candidate in listed}
            resolved.append(routing.Resolved(item, titles.get(chosen), ran))

    started_at = datetime.now(UTC)
    try:
        anyio.run(run)
    finally:  # also after an error: what was paid for is reported
        header = [
            f"- Run: {started_at:%Y-%m-%d %H:%M} UTC; {len(results)} of {len(items)} items,"
            f" {len(resolved)} of {len(resolver_items)} resolver items",
            f"- Planner model: `{settings.planner_model}`, effort low, max_tokens"
            f" {settings.planner_max_tokens}",
            f"- Budget: US$ {spent:.4f} spent of US$ {limit}",
        ]
        report_dir.mkdir(parents=True, exist_ok=True)
        report = report_dir / f"{started_at:%Y-%m-%d}-routing-{settings.planner_model}.md"
        report.write_text(routing.render(results, header, resolved), encoding="utf-8")

    measured = routing.metrics(results, resolved)
    assert measured.not_run == 0, f"{measured.not_run} items did not run: see {report}"
    assert routing.meets_targets(measured), f"routing targets missed: see {report}"
