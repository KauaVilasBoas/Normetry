"""The citation guard (ADR 007): a claim reaches the caller only when every citation checks out.

A citation checks out when its excerpt id was retrieved for this answer and its quote, after the
same normalize_text the corpus parser and the golden dataset use, appears in that chunk's text.
One citation that fails drops the whole claim. An excerpt id written in a kept claim's text (E1)
becomes the excerpt's name (`name_excerpts`). The guard is deterministic and calls no model.
"""

import html
import re
from collections.abc import Mapping
from dataclasses import dataclass

from normetry_ai.ingestion.normalize import locate, normalize_text
from normetry_ai.retrieval.models import RetrievedChunk

# What the web app calls a document with no title (src/web/src/copy.ts, untitledDocument).
UNTITLED_DOCUMENT = "Untitled document"


@dataclass(frozen=True, slots=True)
class Citation:
    """A checked citation, with the copy of the chunk an answer stores (text, source, URL)."""

    chunk: RetrievedChunk
    quote: str  # normalized: a substring of normalize_text(chunk.content)
    # chunk.content[quote_start:quote_end] is the quote as the chunk writes it; None when the
    # match cannot be mapped back to the original text exactly.
    quote_start: int | None = None
    quote_end: int | None = None


@dataclass(frozen=True, slots=True)
class Claim:
    text: str
    citations: tuple[Citation, ...]


def check_claim(
    raw: object, excerpts: Mapping[str, RetrievedChunk], min_quote_words: int
) -> Claim | None:
    """The claim with its citations resolved, or None when any part of it cannot be verified.

    `raw` is model output, so nothing about its shape is assumed.
    """
    if not isinstance(raw, dict):
        return None
    text, citations = raw.get("text"), raw.get("citations")
    if not isinstance(text, str) or not text.strip() or not isinstance(citations, list):
        return None
    checked = []
    for citation in citations:
        if not isinstance(citation, dict):
            return None
        verified = verify_quote(
            citation.get("excerpt_id"), citation.get("quote"), excerpts, min_quote_words
        )
        if verified is None:
            return None
        checked.append(verified)
    if not checked:
        return None
    return Claim(name_excerpts(text, excerpts).strip(), tuple(checked))


def verify_quote(
    excerpt_id: object,
    quote: object,
    excerpts: Mapping[str, RetrievedChunk],
    min_quote_words: int,
) -> Citation | None:
    """The citation when `excerpt_id` was in the prompt and `quote` (model output, so of any type)
    is at least `min_quote_words` long and in that chunk's text; None otherwise."""
    if not isinstance(excerpt_id, str) or not isinstance(quote, str):
        return None
    chunk = excerpts.get(excerpt_id)
    if chunk is None:
        return None
    # The prompt XML-escapes chunk text, so a quote copied from it may carry "&amp;".
    quote = normalize_text(html.unescape(quote))
    if len(quote.split()) < min_quote_words or quote not in normalize_text(chunk.content):
        return None
    start, end = locate(chunk.content, quote) or (None, None)
    return Citation(chunk, quote, start, end)


def name_excerpts(text: str, excerpts: Mapping[str, RetrievedChunk]) -> str:
    """`text` with every excerpt id of `excerpts` (E1, R1, D4: the prompt's ids, which the reader
    never sees) replaced by the excerpt's name, as the web app shows its citation: a regulation
    passage by its source and section ("FDA Food Code 2026 3-501.14"), a document by its title.

    Only whole tokens are replaced (R1 in "R10" or "DR1" stays), and any id not in `excerpts`
    stays as written.
    """
    if not excerpts:
        return text
    ids = re.compile(r"\b(?:" + "|".join(map(re.escape, excerpts)) + r")\b")
    return ids.sub(lambda match: _excerpt_name(excerpts[match.group()]), text)


def _excerpt_name(chunk: RetrievedChunk) -> str:
    if chunk.is_document:
        return chunk.document_title or UNTITLED_DOCUMENT
    return " ".join(filter(None, (chunk.source_title, chunk.section_path)))
