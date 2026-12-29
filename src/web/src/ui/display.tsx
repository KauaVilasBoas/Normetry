import {
  ChevronRight,
  Database,
  Pill,
  Stethoscope,
  Store,
  UtensilsCrossed,
  type LucideIcon,
} from "lucide-react";
import type { ReactNode } from "react";
import { Link } from "react-router";
import { useOverflows } from "./focus";

/** A table header cell (DESIGN.md Table, on the inset header row). */
export const th = "h-9 px-3 text-left text-caption font-medium text-text-muted";

/**
 * A row's link or button stretched over its row (a `relative` one): the whole row opens it, with
 * one tab stop, and its focus ring goes around the row.
 */
export const rowLink =
  "block text-body font-medium after:absolute after:inset-0 focus-visible:outline-none focus-visible:after:outline-2 focus-visible:after:-outline-offset-2 focus-visible:after:outline-mint";

const typeIcons: Record<string, typeof Store | undefined> = {
  Restaurant: UtensilsCrossed,
  Pharmacy: Pill,
  Clinic: Stethoscope,
};

/** Establishment type icon (decorative); unknown types get a generic store. */
export function TypeIcon({ type, className }: { type: string; className: string }) {
  // Own entries only: a type is the server's text, and `constructor` is not an icon.
  const Icon = (Object.hasOwn(typeIcons, type) ? typeIcons[type] : undefined) ?? Store;
  return <Icon aria-hidden="true" className={className} />;
}

/** 28px inset tile with a decorative icon (a KPI card's, an establishment's type). */
export function IconTile({ Icon }: { Icon: LucideIcon }) {
  return (
    <span className="flex size-7 shrink-0 items-center justify-center rounded-sm border border-border bg-inset">
      <Icon aria-hidden="true" className="size-4 text-chart-2" />
    </span>
  );
}

/** 28px tile with the establishment type icon. */
export function TypeTile({ type }: { type: string }) {
  return (
    <IconTile Icon={(Object.hasOwn(typeIcons, type) ? typeIcons[type] : undefined) ?? Store} />
  );
}

/**
 * Records shown inside a surface, apart from its prose (DESIGN.md Record block): an inset panel
 * with a `label` that says what kind of thing this is, a `title`, an optional `count`, the body in
 * a scroller at most 320px tall and an optional `footer`. A group named by the label and the
 * title (`titleId`, which a table inside can be named by too) and described by the footer. The
 * scroller takes a tab stop only when it overflows. `fade`: it fades in. `icon`: what kind of thing
 * it is. `bounded={false}` drops the maximum height, the scroller and its tab stop, for a body
 * that holds buttons. `busy`: the group is `aria-busy`.
 */
export function RecordBlock({
  titleId,
  label,
  title,
  count,
  footer,
  fade = false,
  icon: Icon = Database,
  bounded = true,
  busy,
  children,
}: {
  titleId: string;
  label: string;
  title: string;
  count?: string;
  footer?: string;
  fade?: boolean;
  icon?: LucideIcon;
  bounded?: boolean;
  busy?: boolean;
  children: ReactNode;
}) {
  const { scroller, overflows } = useOverflows<HTMLDivElement>();
  const labelId = `${titleId}-label`;
  const footerId = `${titleId}-footer`;
  return (
    <div
      role="group"
      aria-labelledby={`${labelId} ${titleId}`}
      aria-describedby={footer === undefined ? undefined : footerId}
      aria-busy={busy}
      className={`rounded-sm bg-inset pb-3 ${fade ? "motion-safe:animate-fade-in" : ""}`}
    >
      <div className="flex gap-2 px-3 pt-3 pb-2">
        <Icon aria-hidden="true" className="mt-0.5 size-4 shrink-0 text-text-secondary" />
        <div className="min-w-0 flex-1">
          <p id={labelId} className="text-caption font-medium text-text-secondary">
            {label}
          </p>
          <div className="flex flex-wrap items-baseline justify-between gap-x-3">
            <p id={titleId} className="min-w-0 text-body font-semibold wrap-break-word">
              {title}
            </p>
            {count !== undefined && (
              <p className="text-small text-text-secondary tabular-nums">{count}</p>
            )}
          </div>
        </div>
      </div>
      {bounded ? (
        <div
          ref={scroller}
          // The scroller clips a ring drawn outside it.
          tabIndex={overflows ? 0 : undefined}
          className="max-h-80 overflow-auto focus-visible:-outline-offset-2"
        >
          {children}
        </div>
      ) : (
        children
      )}
      {footer !== undefined && (
        <p id={footerId} className="px-3 pt-2 text-caption text-text-secondary tabular-nums">
          {footer}
        </p>
      )}
    </div>
  );
}

/**
 * A KPI card inside a `<dl>` (DESIGN.md KPI card): the label and its icon tile are the `<dt>`,
 * the value and the footer (a delta, a pill, a caption) are `<dd>`s.
 */
export function KpiCard({
  label,
  Icon,
  value,
  children,
}: {
  label: string;
  Icon: LucideIcon;
  value: ReactNode;
  children?: ReactNode;
}) {
  return (
    <div className="flex flex-col rounded-card border border-border bg-card p-4 motion-safe:animate-fade-in">
      <dt className="flex items-start justify-between gap-3 text-body text-text-secondary">
        {label}
        <IconTile Icon={Icon} />
      </dt>
      <dd className="mt-2 text-kpi font-bold tabular-nums">{value}</dd>
      <dd className="mt-auto flex flex-wrap items-center gap-x-2 gap-y-1 pt-2 text-small text-text-secondary">
        {children}
      </dd>
    </div>
  );
}

/** A native `<details>`: Enter or Space opens it; the chevron turns (not under reduced motion). */
export function Disclosure({
  summary,
  className,
  children,
}: {
  summary: string;
  className: string;
  children: ReactNode;
}) {
  return (
    <details className={`group ${className}`}>
      <summary className="inline-flex min-h-6 cursor-pointer list-none items-center gap-1 rounded-sm text-small font-medium text-mint [&::-webkit-details-marker]:hidden">
        <ChevronRight
          aria-hidden="true"
          className="size-3.5 shrink-0 group-open:rotate-90 motion-safe:transition-transform"
        />
        {summary}
      </summary>
      {children}
    </details>
  );
}

/** 32px initials avatar on --teal; decorative, the name is given in text elsewhere. */
export function Avatar({ name }: { name: string }) {
  const initials = name
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((part) => part[0]?.toUpperCase())
    .join("");
  return (
    <span
      aria-hidden="true"
      className="flex size-8 shrink-0 items-center justify-center rounded-pill bg-teal text-small font-semibold"
    >
      {initials}
    </span>
  );
}

/** Section tabs under the top bar: links, the current one marked with a mint underline. */
export function TabStrip({
  label,
  tabs,
}: {
  label: string;
  tabs: { to: string; label: string; active: boolean }[];
}) {
  return (
    <nav aria-label={label} className="mb-4 flex gap-4 border-b border-border">
      {tabs.map((tab) => (
        <Link
          key={tab.to}
          to={tab.to}
          aria-current={tab.active ? "page" : undefined}
          // Inset ring: the strip is the first thing in the scrolling main, which clips outside it.
          className={`-mb-px flex h-9 items-center rounded-t-sm border-b-2 px-2 text-body font-medium focus-visible:-outline-offset-2 ${
            tab.active
              ? "border-mint text-text-primary"
              : "border-transparent text-text-secondary hover:text-text-primary"
          }`}
        >
          {tab.label}
        </Link>
      ))}
    </nav>
  );
}
