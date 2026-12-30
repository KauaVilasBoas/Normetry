import { useQueryClient } from "@tanstack/react-query";
import { useEffect, useEffectEvent, useRef, useState } from "react";
import {
  cancelPendingActionPath,
  confirmPendingActionPath,
  conversationPendingActionsPath,
  pendingActionsKey,
  usePendingActions,
  type AnswerPart,
  type PendingAction,
} from "../api/chat";
import {
  partTypes,
  pendingActionStatuses,
  permissions,
  problemCodes,
  resultKinds,
} from "../api/contract";
import { can, queryFailed, useMe, type Me } from "../api/queries";
import { useSend, type Sent } from "../api/send";
import { useSession } from "../auth/session";
import { copy, dateTime, format, untilReset } from "../copy";
import { paths } from "../routes";
import { own } from "./records";

/** A confirmation card's place in an answer: a reference to the core's pending action. */
export type ProposalReference = Extract<AnswerPart, { type: typeof partTypes.proposal }>;

/**
 * How a card stands. `pending` is the only one with Cancel and Confirm, and only ever from the
 * core's own copy: the core said Pending and its expiry is still ahead by the browser clock.
 */
export type ProposalState =
  "loading" | "pending" | "confirmed" | "cancelled" | "expired" | "gone" | "unknown";

/**
 * Why a confirm or cancel did not go through, on a card that is still pending. After `denied` and
 * `impossible` (the record is gone, or the stored change no longer validates) Confirm could only
 * fail again, so it goes and Cancel stays.
 */
export interface ProposalNote {
  kind: "refused" | "denied" | "impossible" | "unreachable";
  title: string;
  lines: string[];
}

const isString = (value: unknown): value is string => typeof value === "string";
const text = (value: unknown) => (isString(value) ? value : "");

/**
 * A pending action the card may show, else null. `title` and `details` are the core's, kept as
 * sent for display as text only; a detail without a string label and value is dropped.
 */
export function toPendingAction(value: unknown): PendingAction | null {
  if (typeof value !== "object" || value === null) return null;
  const sent = value as Record<string, unknown>;
  if (!isString(sent.id) || !isString(sent.status)) return null;
  const result = sent.result as Record<string, unknown> | null | undefined;
  return {
    id: sent.id,
    action: text(sent.action),
    title: text(sent.title),
    details: (Array.isArray(sent.details) ? (sent.details as unknown[]) : []).flatMap((row) => {
      const { label, value: shown } = (row ?? {}) as Record<string, unknown>;
      return isString(label) && isString(shown) ? [{ label, value: shown }] : [];
    }),
    status: sent.status,
    expiresAt: text(sent.expiresAt),
    decidedAt: isString(sent.decidedAt) ? sent.decidedAt : null,
    result:
      typeof result === "object" &&
      result !== null &&
      isString(result.kind) &&
      isString(result.id) &&
      isString(result.establishmentId)
        ? {
            kind: result.kind,
            id: result.id,
            establishmentId: result.establishmentId,
            ...(isString(result.inspectionId) && { inspectionId: result.inspectionId }),
          }
        : null,
  };
}

/** The core's status, with its expiry checked against the browser clock. Unknown: no longer available. */
function stateOf({ status, expiresAt }: PendingAction, now: number): ProposalState {
  if (status === pendingActionStatuses.confirmed) return "confirmed";
  if (status === pendingActionStatuses.cancelled) return "cancelled";
  if (status === pendingActionStatuses.expired) return "expired";
  if (status !== pendingActionStatuses.pending) return "gone";
  return Date.parse(expiresAt) <= now ? "expired" : "pending";
}

/** "Dec 29, 2026, 3:52 PM", or undefined for a time that is missing or does not parse. */
const when = (iso: string | null | undefined) =>
  iso && !Number.isNaN(Date.parse(iso)) ? dateTime(iso) : undefined;

const timed = (template: string, iso: string | null | undefined) => {
  const at = when(iso);
  return at === undefined ? undefined : format(template, { when: at });
};

/** The title a card shows: the core's, the part's until then, "Action" for a blank one. */
export const proposalTitle = (title: string) =>
  title.trim() ? title : copy.chat.proposal.untitled;

/** Confirm's label and its working label: the action's verb, by own entries only. */
export const confirmLabels = (action: string | undefined) =>
  own(copy.chat.proposal.verbs, action ?? "") ?? {
    confirm: copy.chat.proposal.confirm,
    working: copy.chat.proposal.confirming,
  };

/** The status row of a card that is loading or decided: its title and its line, if it has one. */
export function statusText(
  state: Exclude<ProposalState, "pending">,
  action: PendingAction | undefined,
): { title: string; line?: string } {
  const say = copy.chat.proposal;
  switch (state) {
    case "loading":
      return { title: say.checking };
    case "confirmed":
      return {
        title: own(say.confirmedResults, action?.result?.kind ?? "") ?? say.confirmed,
        line: timed(say.confirmedAt, action?.decidedAt),
      };
    case "cancelled":
      return { title: say.cancelled, line: timed(say.cancelledAt, action?.decidedAt) };
    case "expired":
      return { title: say.expired, line: timed(say.expiredAt, action?.expiresAt) };
    case "gone":
      // A status the web does not know may have done something: the title alone.
      return {
        title: say.gone,
        line: action && action.status !== pendingActionStatuses.pending ? undefined : say.goneBody,
      };
    case "unknown":
      return { title: say.unknown, line: say.unknownBody };
  }
}

/**
 * The note of a confirm that can no longer succeed (`chat-more-actions.md` §3), by the refusal's
 * code: the record is gone, or the stored change no longer passes validation.
 */
function impossibleNote(code: string | undefined): ProposalNote | undefined {
  const say = copy.chat.proposal;
  const note = (title: string, line: string): ProposalNote => ({
    kind: "impossible",
    title,
    lines: [line],
  });
  if (code === problemCodes.documentNotFound)
    return note(say.documentGoneTitle, say.documentGoneBody);
  if (code === problemCodes.findingNotFound) return note(say.findingGoneTitle, say.recordGoneBody);
  if (code === problemCodes.actionItemNotFound)
    return note(say.actionItemGoneTitle, say.recordGoneBody);
  if (code === problemCodes.validation) return note(say.invalidTitle, say.invalidBody);
  return undefined;
}

/**
 * Where a confirmed card's link goes, when the user may open it: the document, or the inspection
 * (a finding's and an action item's own, which the core sends as `inspectionId`). By the result's
 * kind only, never by a detail's text.
 */
function resultLink(result: PendingAction["result"] | undefined, me: Me | undefined) {
  if (!result) return undefined;
  if (result.kind === resultKinds.document)
    return can(me, permissions.documents.read)
      ? { document: true, to: paths.document(result.id) }
      : undefined;
  const inspectionId =
    result.kind === resultKinds.inspection
      ? result.id
      : result.kind === resultKinds.finding || result.kind === resultKinds.actionItem
        ? result.inspectionId
        : undefined;
  return inspectionId !== undefined && can(me, permissions.inspections.read)
    ? { document: false, to: paths.inspection(inspectionId) }
    : undefined;
}

/**
 * The note a refused confirm or cancel leaves on the card (spec §4). A refusal by the action's
 * own rule closes with "confirm again until"; a quota's or rate limit's wait is worked out once,
 * here, from `Retry-After`.
 */
export function refusalNote(
  { status, code, retryAfter }: Sent & { ok: false },
  expiresAt: string,
  now: number,
): ProposalNote {
  const say = copy.chat.proposal;
  if (status === 403) return { kind: "denied", title: say.deniedTitle, lines: [say.deniedBody] };
  if (status === 0 || status >= 500)
    return { kind: "unreachable", title: say.unreachableTitle, lines: [say.unreachableBody] };
  const impossible = impossibleNote(code);
  if (impossible) return impossible;
  // ponytail: a 429 without Retry-After reads as a minute; the core always sends one.
  const wait = { when: untilReset(now + (retryAfter ?? 60) * 1000, now) };
  const rule = copy.inspections;
  let title = say.refusedTitle;
  let line: string | undefined;
  if (code === problemCodes.inspectionRunning)
    [title, line] = [rule.runningTitle, rule.runningBody];
  else if (code === problemCodes.inspectionQuota)
    [title, line] = [rule.quotaTitle, format(rule.quotaBody, wait)];
  else if (code === problemCodes.inspectionCapacity)
    [title, line] = [rule.capacityTitle, rule.capacityBody];
  else if (code === problemCodes.noIndexedDocuments)
    [title, line] = [say.noDocumentsTitle, rule.noDocumentsBody];
  else if (code === problemCodes.rateLimited)
    [title, line] = [rule.rateLimitedTitle, format(rule.rateLimitedBody, wait)];
  else if (code === problemCodes.inspectionNotCompleted)
    [title, line] = [say.notCompletedTitle, say.notCompletedBody];
  const again = timed(say.confirmAgain, expiresAt);
  return { kind: "refused", title, lines: [line, again].filter((item) => item !== undefined) };
}

/**
 * A confirmation card (spec `chat-confirmation-card.md`): the same for a live answer and a
 * reopened conversation. The part only places and names the card; its title, details, status and
 * expiry are the core's, read once per conversation, so nothing is confirmable before that read
 * answers. Confirm and Cancel go to the core with the card's id alone; a second press while one
 * is in flight sends nothing. One timer flips a pending card to expired. `announce` says what the
 * user cannot see change: a `live` card becoming confirmable or failing to load, a pending card
 * decided or expired, a press that was refused or may not have gone through.
 */
export function useProposal({
  part,
  conversationId,
  establishmentId,
  live,
  announce,
}: {
  part: ProposalReference;
  conversationId: string | undefined;
  /** The selected establishment: a confirmed card links only to its own records. */
  establishmentId: string;
  live: boolean;
  announce: (text: string) => void;
}) {
  const { api } = useSession();
  const queryClient = useQueryClient();
  const { send } = useSend();
  const me = useMe().data;
  const query = usePendingActions(conversationId);
  const key = pendingActionsKey(conversationId);
  const [working, setWorking] = useState<"confirm" | "cancel">();
  const inFlight = useRef(false);
  const [note, setNote] = useState<ProposalNote>();
  // A 403 on confirm, or one that cannot succeed: Confirm stays away until the card is mounted
  // again. A 404 that names no record: the card is gone.
  const [closed, setClosed] = useState(false);
  const [gone, setGone] = useState(false);
  const [now, setNow] = useState(Date.now);
  // The core's answer to this card's own Confirm or Cancel. A decision is final there, so a read
  // that still says Pending was served before it (one in flight for a new card, say) and loses.
  const [decided, setDecided] = useState<PendingAction>();

  const failed = queryFailed(query);
  const read = query.data?.map(toPendingAction).find((item) => item?.id === part.id) ?? undefined;
  const action =
    decided && (!read || read.status === pendingActionStatuses.pending) ? decided : read;
  let state: ProposalState;
  if (failed) state = "unknown";
  else if (gone) state = "gone";
  // Missing from a read that answered: no longer available. While one is on its way: loading.
  else if (!action) state = query.data && !query.isFetching ? "gone" : "loading";
  else state = stateOf(action, now);
  const title = proposalTitle(action ? action.title : part.title);

  // The one timer: at the expiry the clock is read again, which flips the card.
  const expiry = state === "pending" && action ? Date.parse(action.expiresAt) : NaN;
  useEffect(() => {
    if (Number.isNaN(expiry)) return;
    // ponytail: setTimeout holds at most about 24 days; a card lives ten minutes.
    const timer = setTimeout(() => setNow(Date.now()), Math.min(expiry - Date.now(), 2 ** 31 - 1));
    return () => clearTimeout(timer);
  }, [expiry, now]);

  // A live card starts as loading, so one that is drawn already pending (the read answered while
  // a claim before it was revealing) still says its arrival.
  const seen = useRef<ProposalState>(live ? "loading" : state);
  const sayChange = useEffectEvent((before: ProposalState) => {
    if (state === "pending") {
      if (live && before === "loading") announce(format(copy.chat.proposal.arrived, { title }));
    } else if (state === "unknown") {
      if (live) {
        announce(copy.chat.proposal.unknown);
        announce(copy.chat.proposal.unknownBody);
      }
    } else if (before === "pending") {
      announce(
        state === "expired"
          ? format(copy.chat.proposal.expiredAnnounce, { title })
          : statusText(state, action).title,
      );
    }
  });
  useEffect(() => {
    const before = seen.current;
    seen.current = state;
    if (before !== state) sayChange(before);
  }, [state]);

  /**
   * The cards again, without the query's error state: a failure here leaves the card as it is.
   * Resolves this card as the core has it now, null when it is not among them, undefined when the
   * read failed.
   */
  const reread = async () => {
    if (conversationId === undefined) return undefined;
    try {
      const cards = await api.get<unknown[]>(conversationPendingActionsPath(conversationId));
      queryClient.setQueryData(key, cards);
      return cards.map(toPendingAction).find((item) => item?.id === part.id) ?? null;
    } catch {
      return undefined;
    }
  };

  const refused = async (result: Sent & { ok: false }) => {
    // A 404 for the action's record has its own note; any other means the card itself is gone.
    if (result.status === 404 && !impossibleNote(result.code)) {
      setGone(true);
      return;
    }
    // Decided or expired elsewhere is not an error: the card shows the status the core returns.
    if (
      result.code === problemCodes.pendingActionAlreadyDecided ||
      result.code === problemCodes.pendingActionExpired
    ) {
      await query.refetch();
      return;
    }
    // The request may have reached the core: its status first. A status that changed speaks for
    // itself; a card still pending, or a read that failed too, gets the note.
    if (result.status === 0 || result.status >= 500) {
      const current = await reread();
      if (current !== undefined && (!current || stateOf(current, Date.now()) !== "pending")) return;
    }
    const next = refusalNote(result, action?.expiresAt ?? "", Date.now());
    if (next.kind === "denied" || next.kind === "impossible") setClosed(true);
    setNote(next);
    [next.title, ...next.lines].forEach((line) => announce(line));
  };

  const decide = async (kind: "confirm" | "cancel") => {
    if (inFlight.current) return;
    inFlight.current = true;
    setWorking(kind);
    const path = kind === "confirm" ? confirmPendingActionPath : cancelPendingActionPath;
    const result = await send(path(part.id), { method: "POST" });
    // A note is about the press before this one.
    setNote(undefined);
    if (result.ok) {
      const answer = toPendingAction(await result.response.json().catch(() => null));
      if (answer?.id === part.id) setDecided(answer);
      else await reread();
    } else await refused(result);
    inFlight.current = false;
    setWorking(undefined);
  };

  const confirmShown = state === "pending" && !closed;
  const result = state === "confirmed" ? action?.result : undefined;
  const link = resultLink(result, me);
  const here = result?.establishmentId === establishmentId;
  const say = copy.chat.proposal;

  return {
    state,
    title,
    details: action?.details ?? [],
    action,
    working,
    note: state === "pending" ? note : undefined,
    confirmShown,
    // The sentence and the expiry are about confirming: they go with Confirm.
    expires: confirmShown ? timed(copy.chat.proposal.expires, action?.expiresAt) : undefined,
    /** What a confirmed card links to, when it is the selected establishment's. */
    link: here ? link : undefined,
    /** The line that replaces the link for another establishment's. */
    elsewhere:
      link && !here
        ? link.document
          ? say.otherEstablishmentDocument
          : say.otherEstablishment
        : undefined,
    confirm: () => void decide("confirm"),
    cancel: () => void decide("cancel"),
    retrying: failed && query.isFetching,
    retry: () => void query.refetch(),
  };
}
