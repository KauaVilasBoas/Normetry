"""add message tool parts and planner usage

The chat reads the organization's records through the core's tools (ADR 018). An assistant message
keeps what the tools showed in `tool_parts`: `data` (a tool's result, as the user saw it),
`not_allowed` and `unavailable_data` notices, in the order they were sent. They always come before
the claims, so `claims` stays as it is and the two columns together give the message's parts.

ai.model_usage.feature gains `planner`, the one model call that picks the tools.

Grants and the tenant policies of both tables are unchanged: app_ai's SELECT and INSERT cover the
new column.

Revision ID: 175769c9687e
Revises: 44f336bcc937
Create Date: 2026-12-29 13:54:12.344216

"""

from collections.abc import Sequence

from alembic import op

# revision identifiers, used by Alembic.
revision: str = "175769c9687e"
down_revision: str | Sequence[str] | None = "44f336bcc937"
branch_labels: str | Sequence[str] | None = None
depends_on: str | Sequence[str] | None = None


def upgrade() -> None:
    op.execute(
        """
        ALTER TABLE ai.messages
            ADD COLUMN tool_parts jsonb NOT NULL DEFAULT '[]'
                CONSTRAINT messages_tool_parts_check CHECK (jsonb_typeof(tool_parts) = 'array')
        """
    )
    # The values of llm/usage.py UsageFeature; a new feature adds its value here.
    op.execute("ALTER TABLE ai.model_usage DROP CONSTRAINT model_usage_feature_check")
    op.execute(
        """
        ALTER TABLE ai.model_usage
            ADD CONSTRAINT model_usage_feature_check
            CHECK (feature IN ('chat', 'rewrite', 'inspection', 'planner'))
        """
    )


def downgrade() -> None:
    op.execute("ALTER TABLE ai.messages DROP COLUMN tool_parts")
    op.execute("ALTER TABLE ai.model_usage DROP CONSTRAINT model_usage_feature_check")
    # NOT VALID: the planner rows already recorded stay (the table is append-only, and the owner
    # sees no row under RLS); only new rows are held to the old values.
    op.execute(
        """
        ALTER TABLE ai.model_usage
            ADD CONSTRAINT model_usage_feature_check
            CHECK (feature IN ('chat', 'rewrite', 'inspection')) NOT VALID
        """
    )
