"""Conversations and messages in ai.conversations and ai.messages.

Every function takes a connection from tenant_transaction: RLS keeps the tenant to its own rows,
and each query's user filter keeps a user to their own conversations. Results are the chat API's
JSON shapes (src/shared/contracts/chat-api.md); stored claims are kept in that shape already, and
so is what the tools showed (`tool_parts`: data, proposals, notices, and for an action that
needs a target the number of candidates, never their titles; conversations/tools.py).
"""

import json
from collections.abc import Sequence
from enum import StrEnum
from typing import Any
from uuid import UUID

from sqlalchemy import Connection, RowMapping, text

from normetry_ai.conversations.rewrite import Role, Turn

_SUMMARY = "id, establishment_id, title, updated_at"
# How a stored part is named in a follow-up's history when its type alone would mislead.
_MARKERS = {"proposal": "action proposed", "needs_target": "action needs a target"}


class MessageKind(StrEnum):
    """How an answer ended: ai.messages.kind, which a CHECK holds to these values."""

    ANSWER = "answer"  # claims, all or some of them sent
    REFUSAL = "refusal"  # refused, with its reason
    UNAVAILABLE = "unavailable"  # the model failed before any claim, or it could not be stored


def _summary(row: RowMapping) -> dict[str, Any]:
    return {
        "id": row["id"],
        "establishmentId": row["establishment_id"],
        "title": row["title"],
        "updatedAt": row["updated_at"],
    }


def without_documents(claims: Sequence[dict[str, Any]]) -> list[dict[str, Any]]:
    """The claims that cite no document, for a caller without documents.read. A claim with any
    document citation goes whole: its text may restate the document even next to a regulation
    citation."""
    return [
        claim
        for claim in claims
        if not any(citation.get("sourceType") == "document" for citation in claim["citations"])
    ]


def history_text(tool_parts: Sequence[dict[str, Any]], claims: Sequence[dict[str, Any]]) -> str:
    """An answer as a follow-up's rewrite sees it: the claims' text, and for what a tool showed
    only a fixed marker with the tool's name (`[data: list_establishments]`, or `[action
    proposed: start_inspection]` for a proposal: no id, and nothing of whether it was confirmed,
    which this service never learns; `[action needs a target: review_finding]` for an action
    whose record was not told, without the candidates' titles). Records are never put into a
    prompt: their text must not steer a model."""
    markers = [
        f"[{_MARKERS.get(part['type'], part['type'])}: {part['tool']}]" for part in tool_parts
    ]
    return " ".join(markers + [claim["text"] for claim in claims])


def _message(row: RowMapping, documents: bool) -> dict[str, Any]:
    if row["role"] == Role.USER:
        return {
            "id": row["id"],
            "role": Role.USER,
            "text": row["text"],
            "createdAt": row["created_at"],
        }
    claims = row["claims"] if documents else without_documents(row["claims"])
    return {
        "id": row["id"],
        "role": Role.ASSISTANT,
        "kind": row["kind"],
        "reason": row["reason"],
        "language": row["language"],
        "claims": claims,
        # What a tool showed is returned as stored: it was read from the core with this user's
        # own permissions, and is not read again. It always came before the claims.
        "parts": [*row["tool_parts"], *({"type": "claim", **claim} for claim in claims)],
        "createdAt": row["created_at"],
    }


def create_conversation(
    connection: Connection,
    *,
    tenant_id: UUID,
    user_id: str,
    establishment_id: UUID,
    jurisdiction: str,
) -> dict[str, Any]:
    row = connection.execute(
        text(
            f"""
            INSERT INTO ai.conversations (tenant_id, user_id, establishment_id, jurisdiction)
            VALUES (:tenant_id, :user_id, :establishment_id, :jurisdiction)
            RETURNING {_SUMMARY}
            """  # noqa: S608 (fixed column list)
        ),
        {
            "tenant_id": tenant_id,
            "user_id": user_id,
            "establishment_id": establishment_id,
            "jurisdiction": jurisdiction,
        },
    ).mappings()
    return _summary(row.one())


def list_conversations(connection: Connection, user_id: str) -> list[dict[str, Any]]:
    """The user's conversations in every establishment, latest first."""
    rows = connection.execute(
        text(
            f"SELECT {_SUMMARY} FROM ai.conversations"  # noqa: S608 (fixed column list)
            " WHERE user_id = :user_id ORDER BY updated_at DESC, id"
        ),
        {"user_id": user_id},
    ).mappings()
    return [_summary(row) for row in rows]


def get_conversation(
    connection: Connection, user_id: str, conversation_id: UUID, *, documents: bool
) -> dict[str, Any] | None:
    """The user's conversation with its messages in order, or None. Without `documents`
    (documents.read), claims that cite a document are left out."""
    row = (
        connection.execute(
            text(
                f"SELECT {_SUMMARY} FROM ai.conversations"  # noqa: S608 (fixed column list)
                " WHERE id = :id AND user_id = :user_id"
            ),
            {"id": conversation_id, "user_id": user_id},
        )
        .mappings()
        .one_or_none()
    )
    if row is None:
        return None
    messages = connection.execute(
        text(
            "SELECT id, role, text, kind, reason, language, claims, tool_parts, created_at"
            " FROM ai.messages"
            " WHERE conversation_id = :id ORDER BY created_at, id"
        ),
        {"id": conversation_id},
    ).mappings()
    return {**_summary(row), "messages": [_message(message, documents) for message in messages]}


def delete_conversation(connection: Connection, user_id: str, conversation_id: UUID) -> bool:
    """Delete the user's conversation and its messages; False when there is none."""
    deleted = connection.execute(
        text("DELETE FROM ai.conversations WHERE id = :id AND user_id = :user_id"),
        {"id": conversation_id, "user_id": user_id},
    )
    return deleted.rowcount == 1


def start_turn(
    connection: Connection,
    conversation_id: UUID,
    *,
    user_id: str,
    establishment_id: UUID,
    jurisdiction: str,
    question: str,
    history_messages: int,
    documents: bool,
) -> list[Turn] | None:
    """Store the user's question and return the last `history_messages` messages before it.

    None when the conversation is not this user's, or belongs to another establishment or
    jurisdiction: nothing is written then. The first question becomes the title. Without
    `documents` (documents.read), an answer's claims that cite a document are left out of its turn.
    What a tool showed is in the turn as a marker only (`history_text`).
    """
    message_id = connection.execute(
        text(
            """
            WITH turn AS (
                UPDATE ai.conversations SET title = coalesce(title, :question), updated_at = now()
                WHERE id = :id AND user_id = :user_id AND establishment_id = :establishment_id
                  AND jurisdiction = :jurisdiction
                RETURNING tenant_id, id
            )
            INSERT INTO ai.messages (tenant_id, conversation_id, role, text)
            SELECT tenant_id, id, :role, :question FROM turn
            RETURNING id
            """
        ),
        {
            "id": conversation_id,
            "user_id": user_id,
            "establishment_id": establishment_id,
            "jurisdiction": jurisdiction,
            "role": Role.USER,
            "question": question,
        },
    ).scalar_one_or_none()
    if message_id is None:
        return None
    rows = connection.execute(
        text(
            """
            SELECT role, text, claims, tool_parts FROM ai.messages
            WHERE conversation_id = :id AND id <> :message_id
            ORDER BY created_at DESC, id DESC
            LIMIT :limit
            """
        ),
        {"id": conversation_id, "message_id": message_id, "limit": history_messages},
    ).all()
    return [
        Turn(Role.USER, row.text)
        if row.role == Role.USER
        else Turn(
            Role.ASSISTANT,
            history_text(
                row.tool_parts, row.claims if documents else without_documents(row.claims)
            ),
        )
        for row in reversed(rows)
    ]


def store_answer(
    connection: Connection,
    conversation_id: UUID,
    *,
    user_id: str,
    kind: MessageKind,
    reason: str | None,
    language: str | None,
    claims: Sequence[dict[str, Any]],
    tool_parts: Sequence[dict[str, Any]] = (),
) -> None:
    """Store an answer in the user's conversation; nothing when it was deleted meanwhile (or is
    not the user's)."""
    connection.execute(
        text(
            """
            WITH turn AS (
                UPDATE ai.conversations SET updated_at = now() WHERE id = :id AND user_id = :user_id
                RETURNING tenant_id, id
            )
            INSERT INTO ai.messages (tenant_id, conversation_id, role, kind, reason, language,
                                     claims, tool_parts)
            SELECT tenant_id, id, :role, :kind, :reason, :language, CAST(:claims AS jsonb),
                   CAST(:tool_parts AS jsonb)
            FROM turn
            """
        ),
        {
            "id": conversation_id,
            "user_id": user_id,
            "role": Role.ASSISTANT,
            "kind": kind,
            "reason": reason,
            "language": language,
            "claims": json.dumps(list(claims)),
            "tool_parts": json.dumps(list(tool_parts)),
        },
    )
