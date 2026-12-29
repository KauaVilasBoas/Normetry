"""Service configuration, read from `NORMETRY_*` environment variables (or `src/ai/.env`)."""

from decimal import Decimal
from enum import StrEnum
from pathlib import Path
from typing import Literal, Self
from urllib.parse import urlsplit

from pydantic import BaseModel, Field, SecretStr, field_validator, model_validator
from pydantic_settings import BaseSettings, SettingsConfigDict

_CONFIG = SettingsConfigDict(
    env_prefix="NORMETRY_",
    # Always src/ai/.env, whatever the working directory: never the repository root's .env.
    env_file=Path(__file__).resolve().parents[1] / ".env",
    extra="ignore",
    # A rejected value never appears in the error message, so a bad token is not logged.
    hide_input_in_errors=True,
)


class Settings(BaseSettings):
    """Runtime settings of the API and workers."""

    model_config = _CONFIG

    # Shared secret YARP sends on every request. Required: without it the app refuses to start.
    internal_token: SecretStr = Field(min_length=32)
    # The app role (app_ai, DML only). SQLAlchemy URL with the psycopg 3 driver:
    # postgresql+psycopg://user:password@host:5432/db
    database_url: SecretStr | None = None
    # RabbitMQ, amqp://user:password@host:5672/. Set: the service consumes the document queue
    # (messaging/consumer.py), and needs the database and blob storage too. Unset: no consumer.
    rabbitmq_url: SecretStr | None = None
    # The blob storage the core uploads to (Azurite locally), and its container.
    blob_connection_string: SecretStr | None = None
    blob_container: str = Field(default="documents", min_length=3)

    @model_validator(mode="after")
    def _consumer_has_what_it_needs(self) -> Self:
        if self.rabbitmq_url is not None:
            missing = [
                name
                for name, value in (
                    ("NORMETRY_DATABASE_URL", self.database_url),
                    ("NORMETRY_BLOB_CONNECTION_STRING", self.blob_connection_string),
                )
                if value is None
            ]
            if missing:
                raise ValueError(f"NORMETRY_RABBITMQ_URL also needs {' and '.join(missing)}")
        return self


class ParseSettings(BaseSettings):
    """The child process that parses each upload (ingestion/sandbox.py)."""

    model_config = _CONFIG

    # Wall-clock limit: the child is killed and the version fails with parse_error.
    parse_timeout_seconds: float = Field(default=60, gt=0)
    # Address space of the child (RLIMIT_AS), POSIX only; Windows has no memory limit.
    parse_memory_mb: int = Field(default=512, gt=0)


class EmbeddingSettings(BaseSettings):
    """The embedding model (ADR 008), pinned to a Hub commit so every run embeds the same way."""

    model_config = _CONFIG

    embedding_model: str = "BAAI/bge-m3"
    embedding_model_revision: str = "5617a9f61b028005a4858fdac845db406aefb181"


class RetrievalSettings(BaseSettings):
    """Hybrid retrieval (ADR 006): candidate counts, fusion, and the re-ranker pinned like the
    embedding model. Tuned with the retrieval evals (evals/README.md)."""

    model_config = _CONFIG

    # Candidates each search returns before fusion.
    retrieval_vector_k: int = Field(default=50, ge=1)
    retrieval_text_k: int = Field(default=50, ge=1)
    # Reciprocal Rank Fusion constant: score = sum of 1 / (rrf_k + rank).
    retrieval_rrf_k: int = Field(default=60, ge=0)
    # Fused candidates the re-ranker scores (its cost grows with this), and chunks returned.
    retrieval_rerank_candidates: int = Field(default=30, ge=1)
    retrieval_top_k: int = Field(default=10, ge=1)
    # HNSW candidate list per vector search (pgvector's hnsw.ef_search).
    retrieval_hnsw_ef_search: int = Field(default=100, ge=1)
    # The search over one establishment's documents (retrieval/establishment.py) uses the k per
    # search and the RRF constant above, and these two in place of the corpus ones.
    retrieval_establishment_rerank_candidates: int = Field(default=10, ge=1)
    retrieval_establishment_top_k: int = Field(default=5, ge=1)
    # The chat (hybrid.py with an establishment) adds the establishment's documents: k per search
    # and fused candidates re-ranked with the corpus's, and at most this many document chunks in
    # the top k, so documents never crowd the regulation out (fewer than retrieval_top_k).
    retrieval_document_k: int = Field(default=5, ge=1)
    retrieval_document_top_k: int = Field(default=3, ge=1)
    reranker_model: str = "BAAI/bge-reranker-v2-m3"
    reranker_model_revision: str = "953dc6f6f85a1b2dbfca4c34a2796e7dde08d41e"
    # Tokens per (question, chunk) pair; the longest corpus chunk is about 535 tokens.
    reranker_max_length: int = Field(default=1024, ge=1)

    @model_validator(mode="after")
    def _documents_leave_room_for_the_regulation(self) -> Self:
        if self.retrieval_document_top_k >= self.retrieval_top_k:
            raise ValueError(
                "NORMETRY_RETRIEVAL_DOCUMENT_TOP_K must be lower than NORMETRY_RETRIEVAL_TOP_K"
            )
        return self


class ModelPrice(BaseModel):
    """US dollars per million tokens of one model."""

    input: Decimal
    output: Decimal
    cache_write: Decimal  # 5-minute cache writes
    cache_read: Decimal


class AnswerSettings(BaseSettings):
    """The chat model and the citation guard (ADR 007).

    Environment only, never src/ai/.env: the Anthropic API key comes from the AppHost parameter
    `anthropic-api-key` (AppHost user secrets) or from the shell, never from a file.
    """

    model_config = SettingsConfigDict({**_CONFIG, "env_file": None})

    # Without it the service still starts, and every answer is "unavailable".
    anthropic_api_key: SecretStr | None = None
    chat_model: str = "claude-opus-5-5"
    # Thinking counts toward it.
    chat_max_tokens: int = Field(default=16000, gt=0)
    chat_effort: Literal["low", "medium", "high", "xhigh", "max"] = "medium"
    # Below this best re-ranker score the answer is refused before any model call, on the scale of
    # RetrievedChunk.score. 0 refuses only when retrieval returns nothing: in the 2026-11-14 eval
    # the best scores of answerable items (median 0.12, lowest 0.0001) and of refusals (median
    # 0.002, highest 0.72) overlap, and 0.1 would refuse 19 of 44 answerable items. The citation
    # guard does the refusing instead, at the cost of one model call per question it refuses.
    answer_min_rerank_score: float = Field(default=0.0, ge=0)
    # A shorter quote proves nothing: a word like "food" is in most chunks.
    answer_min_quote_words: int = Field(default=4, ge=1)
    # Anthropic list prices (November 2026). A model call with no price here is refused at startup.
    # Set NORMETRY_MODEL_PRICES as JSON to change them.
    model_prices: dict[str, ModelPrice] = {
        "claude-opus-5-5": ModelPrice(
            input=Decimal("4"),
            output=Decimal("20"),
            cache_write=Decimal("5"),
            cache_read=Decimal("0.2"),
        ),
        "claude-sonnet-5-5": ModelPrice(
            input=Decimal("2"),
            output=Decimal("10"),
            cache_write=Decimal("2.5"),
            cache_read=Decimal("0.1"),
        ),
        # Prompts up to 100K tokens; answers stay far below that.
        "claude-haiku-5-5": ModelPrice(
            input=Decimal("0.1"),
            output=Decimal("0.5"),
            cache_write=Decimal("0.125"),
            cache_read=Decimal("0.01"),
        ),
    }

    @model_validator(mode="after")
    def _chat_model_has_a_price(self) -> Self:
        if self.chat_model not in self.model_prices:
            raise ValueError(f"NORMETRY_MODEL_PRICES has no price for {self.chat_model!r}")
        return self


class FollowupRewrite(StrEnum):
    """How a follow-up becomes the standalone question that retrieval and the answer see."""

    MODEL = "model"  # rewritten by rewrite_model
    BASELINE = "baseline"  # the last user turns and the follow-up joined, no model call


class ConversationSettings(BaseSettings):
    """Conversations: how many earlier turns a follow-up sees and how it becomes standalone."""

    model_config = _CONFIG

    # The last N turns (a question and its answer) that go to the model with a follow-up.
    chat_history_turns: int = Field(default=4, ge=0)
    # How a follow-up becomes the standalone question that retrieval and the answer see:
    # "model" rewrites it with rewrite_model; "baseline" joins the last user turns and the
    # follow-up into one query, with no model call. The evals compare the two (#55).
    followup_rewrite: FollowupRewrite = FollowupRewrite.MODEL
    # Needs a price in NORMETRY_MODEL_PRICES (AnswerSettings), checked at startup.
    rewrite_model: str = "claude-haiku-5-5"
    # Thinking counts toward it.
    rewrite_max_tokens: int = Field(default=1024, gt=0)


class ToolSettings(BaseSettings):
    """The chat's read tools (ADR 018): the core's MCP server, and the planner that picks tools."""

    model_config = _CONFIG

    # The core's internal address, set by the AppHost; the tools are at {core_url}/mcp, the only
    # path of the core this service calls. Unset: the chat has no tools.
    core_url: str | None = None
    # For each request to the core's /mcp (connect, and the answer). A slow or missing core costs
    # the turn its tools, never its answer.
    tools_timeout_seconds: float = Field(default=5, gt=0)
    # For the whole tool step of a turn: connecting, the catalog, the planner and the calls. The
    # regulation answer waits for the step, so this is the most the tools can delay it. A normal
    # step takes one to two seconds (a few local requests and one short model call); 10 leaves
    # room for one request that runs to its own timeout and still starts the answer well inside
    # the time a first claim takes (about 18 s at the median). Larger than the request timeout.
    tools_step_timeout_seconds: float = Field(default=10, gt=0)
    # Picks the tools, in one call. Needs a price in NORMETRY_MODEL_PRICES (AnswerSettings),
    # checked at startup.
    planner_model: str = "claude-haiku-5-5"
    # Thinking counts toward it. The reply is tool names and their few arguments.
    planner_max_tokens: int = Field(default=1024, gt=0)
    # The planner's own request timeout. The step's deadline above cancels it first when lower.
    planner_timeout_seconds: float = Field(default=15, gt=0)

    @model_validator(mode="after")
    def _the_step_outlasts_one_request(self) -> Self:
        if self.tools_step_timeout_seconds <= self.tools_timeout_seconds:
            raise ValueError(
                "NORMETRY_TOOLS_STEP_TIMEOUT_SECONDS must be larger than"
                " NORMETRY_TOOLS_TIMEOUT_SECONDS"
            )
        return self

    @field_validator("core_url")
    @classmethod
    def _core_url_is_a_plain_http_address(cls, value: str | None) -> str | None:
        """The delegated token is sent there, so the address is checked at startup: http or
        https, a host, and no userinfo, query or fragment. The value is never echoed."""
        if value is None:
            return None
        try:
            url = urlsplit(value)
            plain = (
                url.scheme in ("http", "https")
                and bool(url.hostname)
                and url.port != 0  # reading it also refuses a port that is not a number
                and not (url.username or url.password or "@" in url.netloc)
                and not (url.query or url.fragment or "?" in value or "#" in value)
            )
        except ValueError:
            plain = False
        if not plain:
            raise ValueError(
                "NORMETRY_CORE_URL must be an http or https URL with a host and no user,"
                " password, query or fragment"
            )
        return value


class InspectionSettings(BaseSettings):
    """The simulated inspection's judge (inspection/judge.py): one call per checklist item."""

    model_config = _CONFIG

    # Needs a price in NORMETRY_MODEL_PRICES (AnswerSettings), checked when the model is built.
    inspection_model: str = "claude-haiku-5-5"
    # Thinking counts toward it. A reply cut short holds no finding, and the call is still paid.
    inspection_max_tokens: int = Field(default=8192, gt=0)
    # Checklist items evaluated at once per inspection (evidence search and judge call).
    inspection_concurrency: int = Field(default=4, ge=1)


class CorpusSettings(BaseSettings):
    """Read only by the corpus ingestion command, as corpus_ingestor: never by the service.

    corpus_ingestor writes the public corpus every tenant reads, so, like the owner URL, its URL
    comes from the environment only, never from src/ai/.env.
    """

    model_config = SettingsConfigDict({**_CONFIG, "env_file": None})

    corpus_database_url: SecretStr | None = None


class MigrationSettings(BaseSettings):
    """Read only by migrations/env.py: the owner role that runs DDL, never the app role.

    Environment only, never src/ai/.env: the owner password must not sit in the service's env file.
    """

    model_config = SettingsConfigDict({**_CONFIG, "env_file": None})

    migrations_database_url: SecretStr | None = None
