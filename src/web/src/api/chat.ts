import { useQuery } from "@tanstack/react-query";
import { useSession } from "../auth/session";
import { partTypes, sourceTypes } from "./contract";
import type { StoredPassage } from "./passages";

/** GET /chat/quota (core). `limit` and `remaining` are null on unlimited plans. */
export interface ChatQuota {
  limit: number | null;
  remaining: number | null;
  resetsAt: string;
}

/** A conversation as the AI service lists it; `title` is the first question, null before one. */
export interface ConversationSummary {
  id: string;
  establishmentId: string;
  title: string | null;
  updatedAt: string;
}

/** A passage an answer cites, by its id in the answer. */
interface CitedPassage extends StoredPassage {
  id: string;
}

/**
 * A copy of the cited passage stored with the answer (ADR 007), so it opens without a fetch: the
 * regulation's, or one of the establishment's own documents (evidence, never a rule).
 */
export type Citation =
  | (CitedPassage & {
      sourceType: typeof sourceTypes.regulation;
      sourceTitle: string;
      sourceVersion: string;
      officialUrl: string | null;
    })
  | (CitedPassage & {
      sourceType: typeof sourceTypes.document;
      documentId: string;
      /** Null on documents uploaded before titles reached the AI service. */
      documentTitle: string | null;
      /** Sop, License, Log, Report, Other, or null. */
      documentType: string | null;
      documentVersion: number;
    });

export interface Claim {
  text: string;
  citations: Citation[];
}

/**
 * One part of an answer, in the order it was streamed (`chat-api.md`, Parts). `result` is the
 * tool's own JSON, a copy stored with the answer: shown as text, never as markup. `readAt` is not
 * the server's: the stored message's `createdAt`, or when the part arrived.
 */
export type AnswerPart =
  | ({ type: typeof partTypes.claim } & Claim)
  | { type: typeof partTypes.data; tool: string; title: string; result: unknown; readAt: string }
  | {
      type: typeof partTypes.notAllowed | typeof partTypes.unavailableData;
      tool: string;
      title: string;
    }
  /** A reference to a pending action; `title` is only a label until the core's copy loads. */
  | { type: typeof partTypes.proposal; id: string; tool: string; title: string }
  /**
   * An action whose record the assistant could not tell. Live, it carries the candidates' titles:
   * the tenant's own text, shown as text only, once. A stored one keeps only how many there were
   * (`candidates` is null). `count` 0: there is nothing the action applies to.
   */
  | {
      type: typeof partTypes.needsTarget;
      tool: string;
      title: string;
      candidates: string[] | null;
      count: number;
      readAt: string;
    };

/**
 * An action the assistant proposed and only the user can confirm (core). `title` and `details`
 * are written by the core: shown as text, never as markup.
 */
export interface PendingAction {
  id: string;
  action: string;
  title: string;
  details: { label: string; value: string }[];
  /** `pendingActionStatuses`. */
  status: string;
  expiresAt: string;
  decidedAt: string | null;
  /**
   * What a confirmed action created or changed (`resultKinds`); `inspectionId` comes with a
   * finding and an action item.
   */
  result: { kind: string; id: string; establishmentId: string; inspectionId?: string } | null;
}

export type ConversationMessage =
  | { id: string; role: "user"; text: string; createdAt: string }
  | {
      id: string;
      role: "assistant";
      kind: "answer" | "refusal" | "unavailable";
      language: string | null;
      claims: unknown[];
      /** Absent on a server from before parts existed: the claims are the answer then. */
      parts?: unknown[];
      createdAt: string;
    };

/** GET /ai/conversations/{id}: the summary plus its messages, oldest first. */
export interface Conversation extends ConversationSummary {
  messages: ConversationMessage[];
}

/** The core's gateway to the AI service. */
const gateway = "/ai";
const conversationsPath = `${gateway}/conversations`;
/** GET one conversation with its messages; DELETE removes it. */
export const conversationPath = (id: string) => `${conversationsPath}/${encodeURIComponent(id)}`;
/** POST starts a conversation in the establishment. */
export const establishmentConversationsPath = (establishmentId: string) =>
  `${gateway}/establishments/${encodeURIComponent(establishmentId)}/conversations`;
/** POST asks a question; the answer streams back. */
export const conversationMessagesPath = (establishmentId: string, conversationId: string) =>
  `${establishmentConversationsPath(establishmentId)}/${encodeURIComponent(conversationId)}/messages`;

const pendingActionsPath = "/pending-actions";
/** GET the caller's proposals of a conversation, oldest first. */
export const conversationPendingActionsPath = (conversationId: string) =>
  `${pendingActionsPath}?conversationId=${encodeURIComponent(conversationId)}`;
/** POST, no body: the user's own confirmation, which runs the action. */
export const confirmPendingActionPath = (id: string) =>
  `${pendingActionsPath}/${encodeURIComponent(id)}/confirm`;
/** POST, no body. */
export const cancelPendingActionPath = (id: string) =>
  `${pendingActionsPath}/${encodeURIComponent(id)}/cancel`;

export const conversationsKey = ["conversations"];
export const pendingActionsKey = (conversationId: string | undefined) => [
  "pending-actions",
  conversationId,
];
export const quotaKey = ["chat-quota"];

/** The caller's conversations in every establishment; the screen filters by establishment. */
export function useConversations(enabled = true) {
  const { api } = useSession();
  return useQuery({
    queryKey: conversationsKey,
    queryFn: () => api.get<ConversationSummary[]>(conversationsPath),
    enabled,
  });
}

/**
 * One conversation. Fetched once per opening: turns asked in the open view are appended to it
 * locally, so a refetch would repeat them. Dropped when the view closes, so reopening refetches.
 */
export function useConversation(id: string | undefined) {
  const { api } = useSession();
  return useQuery({
    queryKey: ["conversation", id],
    queryFn: () => api.get<Conversation>(conversationPath(id ?? "")),
    enabled: id !== undefined,
    staleTime: Infinity,
    gcTime: 0,
  });
}

/**
 * A conversation's confirmation cards, as the core has them now. Unchecked (`unknown[]`): the
 * card reads each through its guard. Read once per opening, and again when the chat asks (a live
 * proposal, Try again); dropped when the view closes, so reopening reads the current status.
 */
export function usePendingActions(conversationId: string | undefined) {
  const { api } = useSession();
  return useQuery({
    queryKey: pendingActionsKey(conversationId),
    queryFn: () => api.get<unknown[]>(conversationPendingActionsPath(conversationId ?? "")),
    enabled: conversationId !== undefined,
    staleTime: Infinity,
    gcTime: 0,
  });
}

/** What is left today. A failure only hides the counter, so it is not retried. */
export function useChatQuota() {
  const { api } = useSession();
  return useQuery({
    queryKey: quotaKey,
    queryFn: () => api.get<ChatQuota>("/chat/quota"),
    retry: false,
  });
}
