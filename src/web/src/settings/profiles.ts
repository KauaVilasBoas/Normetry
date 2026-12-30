import { permissions } from "../api/contract";
import type { ProfileListItem } from "../api/profiles";
import type { ProfileSummary } from "../api/queries";
import { copy, format, locale } from "../copy";

// Matched by system key, never by name, so the names can be translated.
const systemOrder = ["owner", "manager", "auditor"];
const systemRank = ({ systemKey }: ProfileSummary) => {
  const rank = systemOrder.indexOf(systemKey ?? "");
  return rank < 0 ? systemOrder.length : rank;
};

/** Owner, Manager, Auditor, then custom profiles A–Z. */
export function sortProfiles<T extends ProfileSummary>(profiles: T[]): T[] {
  return [...profiles].sort(
    (a, b) => systemRank(a) - systemRank(b) || a.name.localeCompare(b.name, locale),
  );
}

/** "All permissions", "No permissions", "1 permission", "{count} permissions". */
export function countLabel({ grantsAll, permissionCount }: ProfileListItem): string {
  if (grantsAll) return copy.profiles.allPermissions;
  if (permissionCount === 0) return copy.profiles.noPermissions;
  if (permissionCount === 1) return copy.profiles.onePermission;
  return format(copy.profiles.permissions, { count: String(permissionCount) });
}

const areaOf = (name: string) => name.split(".")[0];
const known = Object.keys(copy.permissions);
const rank = (name: string) => {
  const index = known.indexOf(name);
  return index < 0 ? known.length : index;
};

/**
 * The catalog by area, for the editor: known areas and permissions in the copy's order, then
 * unknown ones as sent (an unknown permission joins its area's group, an unknown area comes last).
 */
export function groupPermissions(catalog: string[]) {
  const areas = new Map<string, string[]>();
  for (const name of [...catalog].sort((a, b) => rank(a) - rank(b))) {
    const area = areaOf(name);
    areas.set(area, [...(areas.get(area) ?? []), name]);
  }
  return [...areas].map(([area, names]) => ({
    area,
    legend: copy.areas[area] ?? area,
    description: copy.areaDescriptions[area],
    names,
  }));
}

/** The area of the AI agents' tools, the one group the editor sets apart with a divider. */
export const agentArea = areaOf(permissions.mcp.listEstablishments);

// The data permissions a tool reads with: granting the tool does not grant them.
const toolRequirements: Record<string, string[] | undefined> = {
  [permissions.mcp.listEstablishments]: [permissions.establishments.read],
  [permissions.mcp.startInspection]: [permissions.inspections.run],
  [permissions.mcp.setDocumentExpiry]: [permissions.documents.upload],
  [permissions.mcp.reviewFinding]: [permissions.inspections.review],
  [permissions.mcp.setActionItemStatus]: [permissions.inspections.review],
};

/** What a granted tool still needs; nothing for a tool that is not granted or not known. */
export function missingFor(tool: string, granted: string[]): string[] {
  if (!granted.includes(tool)) return [];
  return (toolRequirements[tool] ?? []).filter((name) => !granted.includes(name));
}

const quoted = (name: string) =>
  format(copy.profiles.quoted, { name: copy.permissions[name]?.label ?? name });
const quotedList = (names: string[]) =>
  new Intl.ListFormat(locale, { type: "conjunction" }).format(names.map(quoted));

/** The note on a granted tool's row while it misses a permission. */
export function missingNote(tool: string, granted: string[]): string | undefined {
  const missing = missingFor(tool, granted);
  return missing.length > 0
    ? format(copy.profiles.needs, { permissions: quotedList(missing) })
    : undefined;
}

/**
 * What to announce when a toggle takes the granted set from `before` to `after`: a tool that
 * starts missing something, or stops while still granted. The toggle may be in another group.
 */
export function missingChanges(catalog: string[], before: string[], after: string[]): string[] {
  return catalog.flatMap((tool) => {
    const was = missingFor(tool, before);
    const now = missingFor(tool, after);
    if (was.length === 0 && now.length > 0)
      return format(copy.profiles.needsAnnounce, {
        tool: quoted(tool),
        permissions: quotedList(now),
      });
    if (was.length > 0 && now.length === 0 && after.includes(tool))
      return format(copy.profiles.needsMet, { tool: quoted(tool) });
    return [];
  });
}

/**
 * Grants or takes one permission (spec decision 3, which the server applies too): granting any
 * permission of an area grants its `.read`, if the catalog has one; taking `.read` away takes the
 * rest of the area.
 */
export function togglePermission(
  granted: string[],
  name: string,
  on: boolean,
  catalog: string[],
): string[] {
  const area = areaOf(name);
  const read = `${area}.read`;
  if (on) {
    const added = name !== read && catalog.includes(read) ? [name, read] : [name];
    return [...new Set([...granted, ...added])];
  }
  return granted.filter((item) => item !== name && !(name === read && areaOf(item) === area));
}

export const sameSet = (a: string[], b: string[]) =>
  a.length === b.length && a.every((item) => b.includes(item));
