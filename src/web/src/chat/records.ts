import type { AnswerPart } from "../api/chat";
import { actionTools, partTypes, tools } from "../api/contract";
import { copy, format } from "../copy";

/** The organization's records in an answer: what a tool returned, and the two notices. */
export type DataPart = Extract<AnswerPart, { type: typeof partTypes.data }>;
export type NoticePart = Extract<
  AnswerPart,
  { type: typeof partTypes.notAllowed | typeof partTypes.unavailableData }
>;

/** An action whose record the assistant could not tell, with the candidates' titles. */
export type TargetPart = Extract<AnswerPart, { type: typeof partTypes.needsTarget }>;

/** A block draws at most this many rows; its count still gives the total. */
export const MAX_ROWS = 100;
const MAX_COLUMNS = 6;

export interface EstablishmentRow {
  name: string;
  /** As sent, for the icon. */
  type: string;
  /** The labels from `copy.ts`, or the value as sent; "" when there is none. */
  typeLabel: string;
  jurisdiction: string;
}

/**
 * How a `data` part is drawn. `rows` and `items` hold at most MAX_ROWS of `total`; `count` is the
 * header's line. Every value in them came from the tool: text only.
 */
export type RecordView =
  | { kind: "establishments"; rows: EstablishmentRow[]; total: number; count: string }
  | {
      kind: "table";
      columns: string[];
      rows: Record<string, unknown>[];
      total: number;
      count: string;
    }
  | { kind: "list"; items: unknown[]; total: number; count: string }
  | { kind: "fields"; entries: [string, unknown][] }
  | { kind: "text"; value: unknown }
  | { kind: "empty"; line: string };

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value);

const text = (value: unknown) => (typeof value === "string" ? value : "");

/** A label by a key the server sent: own entries only, never `constructor` and the like. */
export const own = <T>(labels: Record<string, T>, key: string) =>
  Object.hasOwn(labels, key) ? labels[key] : undefined;

/** An identifier, which no block shows. */
const isIdKey = (key: string) => key === "id" || key.endsWith("_id") || key.endsWith("Id");

const counted = (count: number, one: string, other: string) =>
  count === 1 ? one : format(other, { count: String(count) });

/** The title as sent; "Records" when the tool sent none. */
export const partTitle = (title: string) => (title.trim() ? title : copy.chat.recordsUntitled);

/** "Days left" from `days_left` or `daysLeft`. */
export function keyLabel(key: string) {
  const words = key
    .replace(/([a-z0-9])([A-Z])/g, "$1 $2")
    .replace(/[_\-\s]+/g, " ")
    .trim()
    .toLowerCase();
  return words ? words[0].toUpperCase() + words.slice(1) : key;
}

/**
 * A value as text: a string or number as sent, Yes or No, a nested value as one line of compact
 * JSON; null when there is none.
 */
export function valueText(value: unknown): string | null {
  if (typeof value === "string") return value;
  if (typeof value === "number") return String(value);
  if (typeof value === "boolean") return value ? copy.chat.recordsYes : copy.chat.recordsNo;
  return value === null || value === undefined ? null : JSON.stringify(value);
}

/** `list_establishments`: rows with a name, in the server's order. */
function establishmentsView(result: unknown[]): RecordView {
  const rows = result.flatMap((row): EstablishmentRow[] => {
    if (!isRecord(row) || !text(row.name).trim()) return [];
    const type = text(row.type);
    const code = text(row.jurisdiction);
    return [
      {
        name: text(row.name),
        type,
        typeLabel: own(copy.establishmentTypes, type) ?? type,
        jurisdiction: own(copy.jurisdictions, code)?.name ?? code,
      },
    ];
  });
  if (rows.length === 0) return { kind: "empty", line: copy.chat.establishmentsEmpty };
  return {
    kind: "establishments",
    rows: rows.slice(0, MAX_ROWS),
    total: rows.length,
    count: counted(
      rows.length,
      copy.chat.establishmentsCountOne,
      copy.chat.establishmentsCountOther,
    ),
  };
}

/** A tool the web does not know, by the shape of its JSON. */
function genericView(result: unknown): RecordView {
  const empty: RecordView = { kind: "empty", line: copy.chat.recordsEmpty };
  if (Array.isArray(result)) {
    if (result.length === 0) return empty;
    const total = result.length;
    const count = counted(total, copy.chat.recordsRowsOne, copy.chat.recordsRowsOther);
    const shown: unknown[] = result.slice(0, MAX_ROWS);
    if (!shown.every(isRecord)) return { kind: "list", items: shown, total, count };
    const columns = [...new Set(shown.flatMap((row) => Object.keys(row)))]
      .filter((key) => !isIdKey(key))
      .slice(0, MAX_COLUMNS);
    return columns.length === 0 ? empty : { kind: "table", columns, rows: shown, total, count };
  }
  if (isRecord(result)) {
    const entries = Object.entries(result).filter(([key]) => !isIdKey(key));
    return entries.length === 0 ? empty : { kind: "fields", entries };
  }
  return result === null || result === undefined ? empty : { kind: "text", value: result };
}

export const recordView = ({ tool, result }: DataPart): RecordView =>
  tool === tools.listEstablishments && Array.isArray(result)
    ? establishmentsView(result)
    : genericView(result);

/** A notice's fixed copy, naming the capability by the tool's title. */
export function noticeText(part: NoticePart) {
  const title = partTitle(part.title);
  return part.type === partTypes.notAllowed
    ? { title: format(copy.chat.notAllowedTitle, { title }), body: copy.chat.notAllowedBody }
    : {
        title: format(copy.chat.recordsUnavailableTitle, { title }),
        // An action that could not be prepared read nothing.
        body: actionTools.includes(part.tool)
          ? copy.chat.actionUnavailableBody
          : copy.chat.recordsUnavailableBody,
      };
}

/**
 * How a `needs_target` part is drawn (`chat-more-actions.md` §5): the notice's title and lines
 * and, for a live part with a candidate or more, the block's title, count and at most MAX_ROWS
 * titles. The part carries no total, so `capped` only says that as many as the cap arrived, and
 * the count then reads "First 100", never as a total. A stored part has no titles (they are shown
 * once, live): the notice alone, which says so. `asks`: a question, not "nothing to apply to".
 * The copy is the tool's, by own entries only; the titles are the tenant's text.
 */
export function targetView({ tool, candidates, count }: TargetPart) {
  const say = copy.chat.needsTarget;
  const named = own(say.tools, tool) ?? {
    ...say.other,
    heading: copy.chat.recordsUntitled,
    countOne: copy.chat.recordsRowsOne,
    countOther: copy.chat.recordsRowsOther,
  };
  if (count === 0)
    return { asks: false, title: named.emptyTitle, lines: [named.emptyLine], block: undefined };
  if (candidates === null)
    return {
      asks: true,
      title: named.question,
      lines: [say.couldNotTellThen, say.notKept],
      block: undefined,
    };
  const titles = candidates.slice(0, MAX_ROWS);
  const capped = titles.length === MAX_ROWS;
  return {
    asks: true,
    title: named.question,
    lines: [say.couldNotTell, say.askAgain],
    block: {
      heading: named.heading,
      count: capped
        ? format(say.cappedCount, { shown: String(MAX_ROWS) })
        : counted(titles.length, named.countOne, named.countOther),
      titles,
      capped,
    },
  };
}

/**
 * What the polite region says when a record part arrives in a live answer: a block's title, then
 * its count or its empty line (the rows are not read out); a notice's title, then its line; for
 * an action that needs its record, the notice's title and lines, then the count.
 */
export function partAnnouncement(part: DataPart | NoticePart | TargetPart): string[] {
  if (part.type === partTypes.needsTarget) {
    const { title, lines, block } = targetView(part);
    return [title, ...lines, ...(block ? [block.count] : [])];
  }
  if (part.type !== partTypes.data) {
    const notice = noticeText(part);
    return [notice.title, notice.body];
  }
  const view = recordView(part);
  const arrived = format(copy.chat.recordsArrived, { title: partTitle(part.title) });
  if (view.kind === "empty") return [arrived, view.line];
  return "count" in view ? [arrived, view.count] : [arrived];
}
