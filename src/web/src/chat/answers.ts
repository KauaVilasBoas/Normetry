import type { AnswerPart, ChatQuota, Citation, Claim, ConversationMessage } from "../api/chat";
import { problemCode, seconds } from "../api/client";
import { answerEvents, partTypes, problemCodes, sourceTypes } from "../api/contract";
import { copy, format, untilReset } from "../copy";

/** How a turn's answer stands. `undefined` on a turn: no answer was stored. */
export type AnswerStatus =
  "pending" | "streaming" | "done" | "refusal" | "unavailable" | "network" | "error";

/** A question and its answer. */
export interface Turn {
  key: string;
  question: string;
  status?: AnswerStatus;
  /**
   * What the answer shows, in order, each through `toPart`: a claim has text and at least one
   * citation; the organization's records are a tool's result or a notice.
   */
  parts: AnswerPart[];
  /** The claims' language (`pt` or `en`): the stored answer's, or the streamed claims'. */
  language?: string;
  /** Asked in the open view: its parts reveal and are said, its failures alert and may be retried. */
  live: boolean;
  /** Bumped by Try again, so the reveal starts over. */
  attempt: number;
}

/** The answer is still coming: asked and waiting, or streaming. */
export const answering = ({ status }: Turn) => status === "pending" || status === "streaming";

/** The DOM id of a citation's chip, to give it focus back when the source panel closes. */
export const chipId = (citation: Citation) => `citation-${citation.id}`;

const isString = (value: unknown): value is string => typeof value === "string";

function httpUrl(value: unknown): string | null {
  if (!isString(value)) return null;
  try {
    const url = new URL(value);
    return url.protocol === "https:" || url.protocol === "http:" ? url.href : null;
  } catch {
    return null;
  }
}

/** A non-blank string, else null. */
const optionalString = (value: unknown) => (isString(value) && value.trim() ? value : null);

/**
 * A citation the screen may show. Without `sourceType` (stored before documents could be cited)
 * it is the regulation's; an unknown `sourceType` is dropped.
 */
function toCitation(value: unknown): Citation | null {
  const c = value as Record<string, unknown> | null;
  if (
    !c ||
    !isString(c.id) ||
    !isString(c.language) ||
    !isString(c.sectionPath) ||
    !isString(c.text) ||
    !isString(c.quote)
  )
    return null;
  const passage = {
    id: c.id,
    language: c.language,
    sectionPath: c.sectionPath,
    text: c.text,
    quote: c.quote,
    quoteStart: Number.isInteger(c.quoteStart) ? (c.quoteStart as number) : null,
    quoteEnd: Number.isInteger(c.quoteEnd) ? (c.quoteEnd as number) : null,
  };
  const sourceType = c.sourceType ?? sourceTypes.regulation;
  if (sourceType === sourceTypes.regulation && isString(c.sourceTitle) && isString(c.sourceVersion))
    return {
      ...passage,
      sourceType,
      sourceTitle: c.sourceTitle,
      sourceVersion: c.sourceVersion,
      // Only a web link may become an href; anything else (javascript:, data:) is dropped.
      officialUrl: httpUrl(c.officialUrl),
    };
  if (
    sourceType === sourceTypes.document &&
    optionalString(c.documentId) &&
    Number.isInteger(c.documentVersion)
  )
    return {
      ...passage,
      sourceType,
      documentId: c.documentId as string,
      documentTitle: optionalString(c.documentTitle),
      documentType: optionalString(c.documentType),
      documentVersion: c.documentVersion as number,
    };
  return null;
}

/** A claim the screen may show: text and at least one well-formed citation, nothing else. */
export function toClaim(value: unknown): Claim | null {
  const c = value as { text?: unknown; citations?: unknown } | null;
  if (!c || !isString(c.text) || !c.text.trim() || !Array.isArray(c.citations)) return null;
  const citations = c.citations.map(toCitation).filter((citation) => citation !== null);
  return citations.length > 0 ? { text: c.text, citations } : null;
}

/**
 * A part the screen may show, else null: an unknown `type`, a claim `toClaim` refuses, or a
 * record part that is not an object. `title` and `result` are kept as sent, for display as text
 * only. A `data` part without a `result` has nothing to draw, so it shows as not available.
 * `readAt` is the time a `data` part's footer gives. A proposal keeps its reference only (`id`,
 * `tool`, the fallback `title`): the card's content is read from the core. A `needs_target` part
 * keeps the candidates' non-blank titles when it is live, and only their `count` when it is a
 * stored one (the titles are not kept with the conversation); one with neither a list nor a count,
 * or whose list has nothing usable, shows as not available, never as "nothing to apply to".
 */
export function toPart(type: unknown, value: unknown, readAt: string): AnswerPart | null {
  if (type === partTypes.claim) {
    const claim = toClaim(value);
    return claim && { type, ...claim };
  }
  if (
    (type !== partTypes.data &&
      type !== partTypes.notAllowed &&
      type !== partTypes.unavailableData &&
      type !== partTypes.proposal &&
      type !== partTypes.needsTarget) ||
    typeof value !== "object" ||
    value === null
  )
    return null;
  const { id, tool, title, result, candidates, count } = value as Record<string, unknown>;
  const named = { tool: isString(tool) ? tool : "", title: isString(title) ? title : "" };
  if (type === partTypes.proposal)
    return optionalString(id) ? { type, id: id as string, ...named } : null;
  if (type === partTypes.needsTarget) {
    if (!Array.isArray(candidates))
      return Number.isInteger(count) && (count as number) >= 0
        ? { type, ...named, candidates: null, count: count as number, readAt }
        : { type: partTypes.unavailableData, ...named };
    const titles = (candidates as unknown[]).flatMap((candidate) => {
      const sent = (candidate as { title?: unknown } | null)?.title;
      return optionalString(sent) ? [sent as string] : [];
    });
    return candidates.length > 0 && titles.length === 0
      ? { type: partTypes.unavailableData, ...named }
      : { type, ...named, candidates: titles, count: titles.length, readAt };
  }
  if (type !== partTypes.data) return { type, ...named };
  return result === undefined
    ? { type: partTypes.unavailableData, ...named }
    : { type, ...named, result, readAt };
}

const storedStatus = { answer: "done", refusal: "refusal", unavailable: "unavailable" } as const;

/**
 * Stored messages, oldest first, as turns. An answer without a question before it is skipped. A
 * stored record part was read when its message was created.
 */
export function toTurns(messages: ConversationMessage[]): Turn[] {
  const turns: Turn[] = [];
  for (const message of messages) {
    if (message.role === "user") {
      turns.push({ key: message.id, question: message.text, parts: [], live: false, attempt: 0 });
      continue;
    }
    const turn = turns.at(-1);
    if (message.role !== "assistant" || !turn || turn.status) continue;
    turn.status = storedStatus[message.kind] ?? "done";
    // A server from before parts existed sends only the claims.
    const stored = Array.isArray(message.parts)
      ? message.parts.map((part) =>
          toPart((part as { type?: unknown } | null)?.type, part, message.createdAt),
        )
      : (Array.isArray(message.claims) ? message.claims : []).map((claim) =>
          toPart(partTypes.claim, claim, message.createdAt),
        );
    turn.parts = stored.filter((part) => part !== null);
    turn.language = message.language ?? undefined;
  }
  return turns;
}

/** No byte for this long, keep-alive comments included, and the answer counts as lost. */
export const IDLE_TIMEOUT_MS = 60_000;

class IdleTimeout extends Error {}

function readWithin<T>(read: Promise<T>, ms: number): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const timeout = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new IdleTimeout()), ms);
  });
  return Promise.race([read, timeout]).finally(() => clearTimeout(timer));
}

/**
 * Parses a `text/event-stream` body as it arrives (fields `event` and `data`; comments and other
 * fields are skipped). Throws when nothing arrives for `idleMs` or the stream fails.
 */
export async function* readEvents(
  body: ReadableStream<Uint8Array>,
  idleMs = IDLE_TIMEOUT_MS,
): AsyncGenerator<{ event: string; data: string }> {
  const reader = body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  let event = "";
  let data: string[] = [];
  try {
    for (;;) {
      const { done, value } = await readWithin(reader.read(), idleMs);
      buffer += done ? decoder.decode() : decoder.decode(value, { stream: true });
      // A trailing \r may be half of a \r\n split across chunks: keep it for the next one.
      const end = !done && buffer.endsWith("\r") ? buffer.length - 1 : buffer.length;
      const lines = buffer.slice(0, end).split(/\r\n|\r|\n/);
      buffer = lines.pop()! + buffer.slice(end);
      for (const line of lines) {
        if (line === "") {
          if (data.length > 0) yield { event: event || "message", data: data.join("\n") };
          event = "";
          data = [];
        } else if (!line.startsWith(":")) {
          const colon = line.indexOf(":");
          const field = colon < 0 ? line : line.slice(0, colon);
          const raw = colon < 0 ? "" : line.slice(colon + 1);
          const fieldValue = raw.startsWith(" ") ? raw.slice(1) : raw;
          if (field === "event") event = fieldValue;
          else if (field === "data") data.push(fieldValue);
        }
      }
      // An event without its closing blank line is incomplete, and dropped.
      if (done) return;
    }
  } finally {
    reader.cancel().catch(() => {});
  }
}

/** The stream's final event, or "network" when it failed, went idle or ended without one. */
export type StreamEnd =
  | typeof answerEvents.done
  | typeof answerEvents.refusal
  | typeof answerEvents.unavailable
  | "network";

function parse(data: string): unknown {
  try {
    return JSON.parse(data);
  } catch {
    return null;
  }
}

/**
 * Reads an answer stream: each valid part goes to `onPart` in order (a record part read now, by
 * the browser's clock), with the answer's language that every claim event carries. Resolves to the
 * final event, or "network" when the stream failed, went idle or ended without one. Unknown events
 * are ignored, so nothing but what `toPart` lets through reaches the screen.
 */
export async function streamAnswer(
  response: Response,
  onPart: (part: AnswerPart, language: string | undefined) => void,
  idleMs = IDLE_TIMEOUT_MS,
): Promise<StreamEnd> {
  if (!response.body) return "network";
  try {
    for await (const { event, data } of readEvents(response.body, idleMs)) {
      if (
        event === answerEvents.done ||
        event === answerEvents.refusal ||
        event === answerEvents.unavailable
      )
        return event;
      const value = parse(data);
      const part = toPart(event, value, new Date().toISOString());
      const language = (value as { language?: unknown } | null)?.language;
      if (part) onPart(part, isString(language) ? language : undefined);
    }
  } catch {
    // A failed or idle stream: what arrived stands, the rest is lost.
  }
  return "network";
}

const nextUtcMidnight = (now: number) => {
  const date = new Date(now);
  date.setUTCHours(24, 0, 0, 0);
  return date.toISOString();
};

/**
 * The quota after a `POST .../messages` response: a 429 means none left until `Retry-After`;
 * otherwise the `RateLimit-*` headers, when present, replace what was known.
 */
export function quotaAfter(
  response: Response,
  current: ChatQuota | undefined,
  now = Date.now(),
): ChatQuota | undefined {
  const at = (secs: number | undefined) =>
    secs === undefined ? undefined : new Date(now + secs * 1000).toISOString();
  if (response.status === 429) {
    return {
      limit: current?.limit ?? null,
      remaining: 0,
      resetsAt:
        at(seconds(response.headers, "Retry-After")) ?? current?.resetsAt ?? nextUtcMidnight(now),
    };
  }
  const limit = seconds(response.headers, "RateLimit-Limit");
  const remaining = seconds(response.headers, "RateLimit-Remaining");
  const resetsAt = at(seconds(response.headers, "RateLimit-Reset"));
  if (limit === undefined || remaining === undefined || resetsAt === undefined) return current;
  return { limit, remaining, resetsAt };
}

/**
 * The 429 is the core's rate limit (problem code `rate_limited`, a wait of seconds), not the daily
 * quota (`chat.quota_exceeded`). Reads the body.
 */
export const rateLimited = async (response: Response) =>
  response.status === 429 && (await problemCode(response)) === problemCodes.rateLimited;

export function quotaNoticeText(quota: ChatQuota, now = Date.now()) {
  const when = untilReset(Date.parse(quota.resetsAt), now);
  return {
    title: copy.quota.reachedTitle,
    body:
      quota.limit === null
        ? format(copy.quota.reachedBodyNoLimit, { when })
        : format(copy.quota.reachedBody, { limit: String(quota.limit), when }),
  };
}
