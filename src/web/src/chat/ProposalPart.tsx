import {
  CircleAlert,
  CircleCheck,
  CircleX,
  ClipboardCheck,
  FileText,
  Lock,
  TimerOff,
  UserCheck,
  WifiOff,
} from "lucide-react";
import { useId, type ReactNode } from "react";
import { Link } from "react-router";
import { copy } from "../copy";
import { arrivalState } from "../routes";
import { useRefocusWhenGone } from "../ui/focus";
import { Button, Notice, RecordBlock, RetryButton, Spinner, textAction } from "../ui/primitives";
import {
  confirmLabels,
  statusText,
  useProposal,
  type ProposalNote,
  type ProposalReference,
  type ProposalState,
} from "./proposals";

const glyph = "size-4";
const statusIcons: Record<Exclude<ProposalState, "pending">, ReactNode> = {
  loading: <Spinner />,
  // Mint, not the success green: done, not Compliant.
  confirmed: <CircleCheck aria-hidden="true" className={`${glyph} text-mint`} />,
  cancelled: <CircleX aria-hidden="true" className={glyph} />,
  expired: <TimerOff aria-hidden="true" className={glyph} />,
  gone: <CircleAlert aria-hidden="true" className={glyph} />,
  unknown: <CircleAlert aria-hidden="true" className={glyph} />,
};
const noteIcons: Record<ProposalNote["kind"], ReactNode> = {
  refused: <CircleAlert aria-hidden="true" className={glyph} />,
  impossible: <CircleAlert aria-hidden="true" className={glyph} />,
  denied: <Lock aria-hidden="true" className={glyph} />,
  unreachable: <WifiOff aria-hidden="true" className={glyph} />,
};

// A notice inside the card: on the card's own surface, within its padding. Its action takes a
// line of its own below 640px.
const inCard = "pb-0";
const noticeAction = "w-full sm:w-auto";
const held = "aria-disabled:hover:bg-transparent";
// The button that was not pressed, while the other works: the Disabled control.
const dimmed = "opacity-50";

/**
 * A confirmation card in an answer: an action the assistant proposed, which runs only when the
 * user presses Confirm. Drawn from the core's own copy of it; everything from the core or the
 * stream is a text node. Cancel comes first, so the first stop is the safe one. A control that
 * held focus and went away hands it to the status row, the note or the sentence, never to Confirm.
 */
export function ProposalPart({
  part,
  conversationId,
  establishmentId,
  live,
  announce,
}: {
  part: ProposalReference;
  conversationId: string | undefined;
  establishmentId: string;
  /** From an answer asked in the open view: it fades in and is announced. */
  live: boolean;
  announce: (text: string) => void;
}) {
  const titleId = useId();
  const statusId = `${titleId}-status`;
  const noteId = `${titleId}-note`;
  const sentenceId = `${titleId}-sentence`;
  const card = useProposal({ part, conversationId, establishmentId, live, announce });
  // Confirm went away (a 403 or a confirm that cannot succeed leaves the note), the buttons did, or Try again did.
  useRefocusWhenGone(card.confirmShown, statusId, noteId);
  useRefocusWhenGone(card.state === "pending", statusId);
  useRefocusWhenGone(card.state === "unknown", statusId, sentenceId, noteId);

  const say = copy.chat.proposal;
  const labels = confirmLabels(card.action?.action);
  const busy = card.working !== undefined;
  return (
    <RecordBlock
      titleId={titleId}
      icon={UserCheck}
      label={say.label}
      title={card.title}
      footer={card.expires}
      fade={live}
      bounded={false}
      busy={card.state === "loading" || busy}
    >
      {card.details.length > 0 && (
        <dl className="px-3">
          {card.details.map(({ label, value }, index) => (
            <div key={index} className="py-1 sm:grid sm:grid-cols-3 sm:items-baseline sm:gap-3">
              <dt className="text-small text-text-secondary">{label}</dt>
              {/* pre-wrap: a reason shows the line breaks it will be saved with. Prose, so not tabular. */}
              <dd className="text-body wrap-break-word whitespace-pre-wrap sm:col-span-2">
                {value}
              </dd>
            </div>
          ))}
        </dl>
      )}
      {card.state === "pending" ? (
        <>
          {card.confirmShown && (
            <p id={sentenceId} tabIndex={-1} className="mt-3 px-3 text-body text-text-secondary">
              {say.sentence}
            </p>
          )}
          {card.note && (
            <Notice
              id={noteId}
              tabIndex={-1}
              className={inCard}
              icon={noteIcons[card.note.kind]}
              title={card.note.title}
            >
              {card.note.lines.map((line, index) => (
                <p key={index}>{line}</p>
              ))}
            </Notice>
          )}
          <div className="mt-3 flex flex-col gap-2 px-3 sm:flex-row sm:justify-end">
            {/* aria-disabled, not disabled, while working: focus stays on the pressed button. */}
            <Button
              variant="secondary"
              aria-disabled={busy}
              className={`${held} ${card.working === "confirm" ? dimmed : ""}`}
              onClick={busy ? undefined : card.cancel}
            >
              {card.working === "cancel" && <Spinner />}
              {card.working === "cancel" ? say.cancelling : say.cancel}
            </Button>
            {card.confirmShown && (
              <Button
                variant="primary"
                aria-disabled={busy}
                aria-describedby={card.note ? `${noteId} ${sentenceId}` : sentenceId}
                className={`aria-disabled:hover:bg-mint ${card.working === "cancel" ? dimmed : ""}`}
                onClick={busy ? undefined : card.confirm}
              >
                {card.working === "confirm" && <Spinner surface="mint" />}
                {card.working === "confirm" ? labels.working : labels.confirm}
              </Button>
            )}
          </div>
        </>
      ) : (
        <StatusRow id={statusId} card={card} state={card.state} />
      )}
    </RecordBlock>
  );
}

/** A loading or decided card's one line of status, in place of the sentence, buttons and footer. */
function StatusRow({
  id,
  card,
  state,
}: {
  id: string;
  card: ReturnType<typeof useProposal>;
  state: Exclude<ProposalState, "pending">;
}) {
  const say = copy.chat.proposal;
  const { title, line } = statusText(state, card.action);
  const action =
    state === "unknown" ? (
      <RetryButton
        className={noticeAction}
        label={say.tryAgain}
        retrying={card.retrying}
        onRetry={card.retry}
      />
    ) : card.link ? (
      <div className={noticeAction}>
        <Link to={card.link.to} state={arrivalState} className={`${textAction} gap-1.5`}>
          {card.link.document ? (
            <FileText aria-hidden="true" className={glyph} />
          ) : (
            <ClipboardCheck aria-hidden="true" className={glyph} />
          )}
          {card.link.document ? say.openDocument : say.viewInspection}
        </Link>
      </div>
    ) : undefined;
  return (
    <Notice
      id={id}
      tabIndex={-1}
      className={`${inCard} pt-2`}
      icon={statusIcons[state]}
      title={title}
      action={action}
    >
      {(line !== undefined || card.elsewhere !== undefined) && (
        <>
          {line !== undefined && <p>{line}</p>}
          {card.elsewhere !== undefined && <p>{card.elsewhere}</p>}
        </>
      )}
    </Notice>
  );
}
