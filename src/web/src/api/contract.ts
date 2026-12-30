// The values the API sends and the app compares against, each named once. Screens use these
// objects, never the string itself; the types that need a value derive it from here.

/** The permission catalog, as `Normetry.Domain/Identity/Permissions.cs` names it. */
export const permissions = {
  establishments: { read: "establishments.read", manage: "establishments.manage" },
  documents: { read: "documents.read", upload: "documents.upload", delete: "documents.delete" },
  chat: { ask: "chat.ask" },
  inspections: { read: "inspections.read", run: "inspections.run", review: "inspections.review" },
  profiles: { read: "profiles.read", manage: "profiles.manage" },
  mcp: {
    listEstablishments: "mcp.list_establishments",
    startInspection: "mcp.start_inspection",
    setDocumentExpiry: "mcp.set_document_expiry",
    reviewFinding: "mcp.review_finding",
    setActionItemStatus: "mcp.set_action_item_status",
  },
  audit: { read: "audit.read" },
} as const;

/** The `code` of a problem response the app reacts to (`problemCode` reads it). */
export const problemCodes = {
  validation: "validation",
  rateLimited: "rate_limited",
  unsupportedFormat: "document.unsupported_format",
  invalidContent: "document.invalid_content",
  emptyDocument: "document.empty",
  tooLarge: "document.too_large",
  documentLimitReached: "document.limit_reached",
  versionLimitReached: "document.version_limit_reached",
  versionInFlight: "document.version_in_flight",
  inspectionQuota: "inspection_quota",
  inspectionRunning: "inspection_running",
  inspectionCapacity: "inspection_capacity",
  noIndexedDocuments: "no_indexed_documents",
  inspectionNotCompleted: "inspection_not_completed",
  documentNotFound: "document.not_found",
  findingNotFound: "finding.not_found",
  actionItemNotFound: "action_item.not_found",
  lastOwner: "profile.last_owner",
  nameTaken: "profile.name_taken",
  pendingActionNotFound: "pending_action.not_found",
  pendingActionAlreadyDecided: "pending_action.already_decided",
  pendingActionExpired: "pending_action.expired",
} as const;

/** A document version's `status`. */
export const documentStatuses = {
  uploaded: "Uploaded",
  processing: "Processing",
  indexed: "Indexed",
  failed: "Failed",
} as const;

/** An inspection's `status`. */
export const inspectionStatuses = {
  requested: "Requested",
  running: "Running",
  completed: "Completed",
  failed: "Failed",
} as const;

/** A finding's `reviewStatus`. */
export const reviewStatuses = {
  pending: "Pending",
  accepted: "Accepted",
  rejected: "Rejected",
  edited: "Edited",
} as const;

/** An action item's `status`. */
export const actionStatuses = { open: "Open", done: "Done" } as const;

/** A finding's `verdict`. */
export const verdicts = {
  compliant: "compliant",
  nonCompliant: "non_compliant",
  insufficientEvidence: "insufficient_evidence",
} as const;

/** A finding's `severity`. */
export const severities = { critical: "critical", major: "major", minor: "minor" } as const;

/** A chat citation's `sourceType` (`chat-api.md`). */
export const sourceTypes = { regulation: "regulation", document: "document" } as const;

/**
 * An answer part's `type` (`chat-api.md`, Parts): a claim, the organization's records (what a
 * tool returned, a tool the user's profiles do not allow, a result that cannot be shown), an
 * action proposed for the user to confirm (a reference to the core's pending action), or an
 * action whose record the assistant could not tell (the candidates' titles).
 */
export const partTypes = {
  claim: "claim",
  data: "data",
  notAllowed: "not_allowed",
  unavailableData: "unavailable_data",
  proposal: "proposal",
  needsTarget: "needs_target",
} as const;

/** The tools whose `result` has its own renderer; any other gets the generic one. */
export const tools = { listEstablishments: "list_establishments" } as const;

/** A pending action's `action`: the ones whose Confirm names its verb; any other reads "Confirm". */
export const actions = {
  startInspection: "start_inspection",
  setDocumentExpiry: "set_document_expiry",
  reviewFinding: "review_finding",
  setActionItemStatus: "set_action_item_status",
} as const;

/** The tools that propose an action instead of reading records (their notices say so). */
export const actionTools: readonly string[] = Object.values(actions);

/** A pending action's `status`. Expired is derived by the core: pending past its expiry. */
export const pendingActionStatuses = {
  pending: "Pending",
  confirmed: "Confirmed",
  cancelled: "Cancelled",
  expired: "Expired",
} as const;

/** A confirmed action's `result.kind`: what it created or changed, for the link the card offers. */
export const resultKinds = {
  inspection: "inspection",
  document: "document",
  finding: "finding",
  actionItem: "action_item",
} as const;

/**
 * The events of an answer stream (`chat-api.md`, Stream): one per part, named by its type, then
 * exactly one of the others.
 */
export const answerEvents = {
  ...partTypes,
  done: "done",
  refusal: "refusal",
  unavailable: "unavailable",
} as const;
