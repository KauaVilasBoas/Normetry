import { CircleAlert, CircleQuestionMark, Lock, SearchX } from "lucide-react";
import { memo, useId } from "react";
import { partTypes } from "../api/contract";
import { copy, dateTime, format } from "../copy";
import { Notice, RecordBlock, th, TypeIcon } from "../ui/primitives";
import {
  keyLabel,
  MAX_ROWS,
  noticeText,
  partTitle,
  recordView,
  targetView,
  valueText,
  type DataPart,
  type EstablishmentRow,
  type NoticePart,
  type RecordView,
  type TargetPart,
} from "./records";

const cell = "px-3 py-2 align-top text-body";
const line = "px-3 text-body";

/**
 * What a tool returned, in a record block: the establishments table, or the generic renderer for
 * a tool the web does not know. Everything from the part is a text node. `fade`: a live answer's.
 * Memoized: the claims after it re-render the answer with every revealed word.
 */
export const RecordPart = memo(function RecordPart({
  part,
  fade,
}: {
  part: DataPart;
  fade: boolean;
}) {
  const titleId = useId();
  const view = recordView(part);
  return (
    <RecordBlock
      titleId={titleId}
      label={copy.chat.recordsLabel}
      title={partTitle(part.title)}
      count={"count" in view ? view.count : undefined}
      // A stored message always has its time; without one there is nothing true to say.
      footer={
        Number.isNaN(Date.parse(part.readAt))
          ? undefined
          : format(copy.chat.recordsReadAt, { when: dateTime(part.readAt) })
      }
      fade={fade}
    >
      <RecordBody view={view} titleId={titleId} />
      {"total" in view && view.total > MAX_ROWS && (
        <p className="px-3 pt-2 text-small text-text-secondary tabular-nums">
          {format(copy.chat.recordsTruncated, {
            shown: String(MAX_ROWS),
            count: String(view.total),
          })}
        </p>
      )}
    </RecordBlock>
  );
});

/** "Not allowed" or "not available", in the slot a record block would take. */
export function RecordNotice({ part }: { part: NoticePart }) {
  const { title, body } = noticeText(part);
  const Icon = part.type === partTypes.notAllowed ? Lock : CircleAlert;
  return (
    <Notice icon={<Icon aria-hidden="true" className="size-4" />} title={title}>
      <p>{body}</p>
    </Notice>
  );
}

/**
 * "Which one do you mean?" (`chat-more-actions.md` §5): the assistant could not tell which record
 * an action is for, so no card exists. A notice with the question over the candidates' titles in
 * a record block, or the notice alone when there is nothing the action applies to or the part is
 * a stored one, whose titles are not kept. The titles are the tenant's text: plain text nodes,
 * never a control. `fade`: a live answer's.
 */
export const NeedsTargetPart = memo(function NeedsTargetPart({
  part,
  fade,
}: {
  part: TargetPart;
  fade: boolean;
}) {
  const titleId = useId();
  const { asks, title, lines, block } = targetView(part);
  const Icon = asks ? CircleQuestionMark : SearchX;
  return (
    <div className={`flex flex-col gap-2 ${fade ? "motion-safe:animate-fade-in" : ""}`}>
      <Notice icon={<Icon aria-hidden="true" className="size-4" />} title={title}>
        {lines.map((text, index) => (
          <p key={index}>{text}</p>
        ))}
      </Notice>
      {block && (
        <RecordBlock
          titleId={titleId}
          label={copy.chat.recordsLabel}
          title={block.heading}
          count={block.count}
          footer={
            Number.isNaN(Date.parse(part.readAt))
              ? undefined
              : format(copy.chat.recordsReadAt, { when: dateTime(part.readAt) })
          }
        >
          <ul aria-labelledby={titleId}>
            {block.titles.map((candidate, index) => (
              <li
                key={index}
                className="min-h-9 border-t border-border px-3 py-2 text-body wrap-break-word first:border-t-0"
              >
                {candidate}
              </li>
            ))}
          </ul>
          {block.capped && (
            <p className="px-3 pt-2 text-small text-text-secondary tabular-nums">
              {format(copy.chat.needsTarget.capped, { shown: String(MAX_ROWS) })}
            </p>
          )}
        </RecordBlock>
      )}
    </div>
  );
});

function RecordBody({ view, titleId }: { view: RecordView; titleId: string }) {
  switch (view.kind) {
    case "establishments":
      return <Establishments rows={view.rows} titleId={titleId} />;
    case "table":
      return (
        <table aria-labelledby={titleId} className="min-w-full">
          <thead className="sticky top-0 bg-inset">
            <tr>
              {view.columns.map((column) => (
                <th key={column} scope="col" className={`${th} whitespace-nowrap`}>
                  {keyLabel(column)}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {view.rows.map((row, index) => (
              <tr key={index} className="h-9 border-t border-border">
                {view.columns.map((column) => (
                  <td key={column} className={`${cell} max-w-60 wrap-break-word tabular-nums`}>
                    <Value value={row[column]} />
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      );
    case "list":
      return (
        <ul className={`${line} wrap-break-word tabular-nums`}>
          {view.items.map((item, index) => (
            <li key={index}>
              <Value value={item} />
            </li>
          ))}
        </ul>
      );
    case "fields":
      return (
        <dl className="px-3">
          {view.entries.map(([key, value]) => (
            <div key={key} className="py-1 sm:grid sm:grid-cols-3 sm:items-baseline sm:gap-3">
              <dt className="text-small text-text-secondary">{keyLabel(key)}</dt>
              <dd className="text-body wrap-break-word tabular-nums sm:col-span-2">
                <Value value={value} />
              </dd>
            </div>
          ))}
        </dl>
      );
    case "text":
      return (
        <p className={`${line} wrap-break-word tabular-nums`}>
          <Value value={view.value} />
        </p>
      );
    case "empty":
      return <p className={`${line} text-text-secondary`}>{view.line}</p>;
  }
}

/**
 * The establishments as a table: the name is the row's header, takes the width the other columns
 * leave and wraps inside it. Below 640px the Type and Jurisdiction columns give way to a second
 * line under the name.
 */
function Establishments({ rows, titleId }: { rows: EstablishmentRow[]; titleId: string }) {
  const wide = "hidden whitespace-nowrap text-text-secondary sm:table-cell";
  return (
    <table aria-labelledby={titleId} className="w-full">
      <thead className="sticky top-0 bg-inset">
        <tr>
          <th scope="col" className={th}>
            {copy.chat.establishmentsColumn}
          </th>
          <th scope="col" className={`${th} hidden sm:table-cell`}>
            {copy.chat.establishmentsType}
          </th>
          <th scope="col" className={`${th} hidden sm:table-cell`}>
            {copy.chat.establishmentsJurisdiction}
          </th>
        </tr>
      </thead>
      <tbody>
        {rows.map((row, index) => {
          const meta =
            row.typeLabel && row.jurisdiction
              ? format(copy.chat.establishmentsMeta, {
                  type: row.typeLabel,
                  jurisdiction: row.jurisdiction,
                })
              : row.typeLabel || row.jurisdiction;
          return (
            <tr key={index} className="h-9 border-t border-border">
              <th scope="row" className={`${cell} w-full max-w-0 text-left font-medium`}>
                <span className="flex gap-2">
                  <TypeIcon
                    type={row.type}
                    className="mt-0.5 size-4 shrink-0 text-text-secondary"
                  />
                  <span className="min-w-0 wrap-break-word">
                    {row.name}
                    {meta && (
                      <span className="block text-small font-normal text-text-secondary sm:hidden">
                        {meta}
                      </span>
                    )}
                  </span>
                </span>
              </th>
              <td className={`${cell} ${wide}`}>{row.typeLabel}</td>
              <td className={`${cell} ${wide}`}>{row.jurisdiction}</td>
            </tr>
          );
        })}
      </tbody>
    </table>
  );
}

/** A value from a tool's result, as text; a dash, and "No value" for the ear, when there is none. */
function Value({ value }: { value: unknown }) {
  const shown = valueText(value);
  if (shown !== null) return shown;
  return (
    <>
      <span aria-hidden="true">—</span>
      <span className="sr-only">{copy.chat.recordsNoValue}</span>
    </>
  );
}
