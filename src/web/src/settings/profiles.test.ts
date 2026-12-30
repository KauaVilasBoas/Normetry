import { describe, expect, it } from "vitest";
import { allPermissions } from "../test/fakes";
import {
  countLabel,
  groupPermissions,
  missingChanges,
  missingFor,
  missingNote,
  sortProfiles,
  togglePermission,
} from "./profiles";

const profile = (name: string, systemKey: "owner" | "manager" | "auditor" | null = null) => ({
  id: name,
  name,
  systemKey,
});

describe("sortProfiles", () => {
  it("puts Owner, Manager and Auditor first by system key, then custom profiles A–Z", () => {
    const sorted = sortProfiles([
      profile("Zeladoria"),
      profile("Auditoria", "auditor"),
      profile("Kitchen lead"),
      profile("Dono", "owner"),
      profile("Gerente", "manager"),
    ]);

    expect(sorted.map((item) => item.name)).toEqual([
      "Dono",
      "Gerente",
      "Auditoria",
      "Kitchen lead",
      "Zeladoria",
    ]);
  });
});

describe("countLabel", () => {
  it.each([
    [true, 8, "All permissions"],
    [false, 0, "No permissions"],
    [false, 1, "1 permission"],
    [false, 7, "7 permissions"],
  ])("grantsAll %s, %i permissions: %s", (grantsAll, permissionCount, label) => {
    expect(countLabel({ ...profile("x"), grantsAll, permissionCount })).toBe(label);
  });
});

describe("groupPermissions", () => {
  it("groups by area in the editor's order, with unknown names as sent at the end", () => {
    const groups = groupPermissions([
      "reports.read",
      ...[...allPermissions].reverse(),
      "documents.share",
    ]);

    expect(groups.map((group) => [group.legend, group.names])).toEqual([
      ["Establishments", ["establishments.read", "establishments.manage"]],
      ["Documents", ["documents.read", "documents.upload", "documents.delete", "documents.share"]],
      ["Simulated Inspection", ["inspections.read", "inspections.run", "inspections.review"]],
      ["Ask the Regulation", ["chat.ask"]],
      ["Profiles", ["profiles.read", "profiles.manage"]],
      ["reports", ["reports.read"]],
    ]);
  });
});

describe("AI agents' tools", () => {
  const tool = "mcp.list_establishments";

  it("groups them last among the known areas, with the intro line", () => {
    const groups = groupPermissions(["reports.read", "mcp.new_tool", tool, ...allPermissions]);

    expect(groups.map((group) => group.legend).slice(-3)).toEqual([
      "Profiles",
      "AI agents",
      "reports",
    ]);
    expect(groups.at(-2)?.names).toEqual([tool, "mcp.new_tool"]);
    expect(groups.at(-2)?.description).toMatch(/^What an AI agent, such as Claude, may do/);
    expect(groups.at(-3)?.description).toBeUndefined();
  });

  it("come after the audit trail, which the server lists after them", () => {
    const groups = groupPermissions([...allPermissions, tool, "audit.read"]);

    expect(groups.map((group) => [group.legend, group.names]).slice(-3)).toEqual([
      ["Profiles", ["profiles.read", "profiles.manage"]],
      ["Audit trail", ["audit.read"]],
      ["AI agents", [tool]],
    ]);
    expect(groups.at(-2)?.description).toBeUndefined();
  });

  it.each([
    ["granted without what it reads", [tool, "chat.ask"], ["establishments.read"]],
    ["granted with what it reads", [tool, "establishments.read"], []],
    ["not granted", ["chat.ask"], []],
  ])("missingFor, %s", (_case, granted, missing) => {
    expect(missingFor(tool, granted)).toEqual(missing);
  });

  it.each([
    ["mcp.start_inspection", "inspections.run"],
    ["mcp.set_document_expiry", "documents.upload"],
    ["mcp.review_finding", "inspections.review"],
    ["mcp.set_action_item_status", "inspections.review"],
  ])("%s needs %s, and nothing once it is granted", (action, needed) => {
    expect(missingFor(action, [action])).toEqual([needed]);
    expect(missingFor(action, [action, needed])).toEqual([]);
  });

  it("lists the tools that propose an action in the editor's order", () => {
    const sent = [
      "mcp.set_action_item_status",
      "mcp.review_finding",
      "mcp.set_document_expiry",
      "mcp.start_inspection",
      tool,
    ];

    expect(groupPermissions(sent)[0].names).toEqual([...sent].reverse());
  });

  it("misses nothing for a tool it does not know", () => {
    expect(missingFor("mcp.new_tool", ["mcp.new_tool"])).toEqual([]);
    expect(missingNote("mcp.new_tool", ["mcp.new_tool"])).toBeUndefined();
  });

  it("says what is missing with the permission's label", () => {
    expect(missingNote(tool, [tool])).toBe(
      "Won't work yet: this profile also needs “View establishments”.",
    );
    expect(missingNote(tool, [tool, "establishments.read"])).toBeUndefined();
  });

  it("announces a need that starts or is met, and nothing when the tool is taken away", () => {
    const catalog = [...allPermissions, tool];

    expect(missingChanges(catalog, [], [tool])).toEqual([
      "“List establishments” won't work for AI agents until this profile has “View establishments”.",
    ]);
    expect(missingChanges(catalog, [tool, "establishments.read"], [tool])).toHaveLength(1);
    expect(missingChanges(catalog, [tool], [tool, "establishments.read"])).toEqual([
      "“List establishments” no longer needs anything else.",
    ]);
    expect(missingChanges(catalog, [tool], [])).toEqual([]);
    expect(missingChanges(catalog, [tool], [tool, "chat.ask"])).toEqual([]);
  });
});

describe("togglePermission", () => {
  it("grants the area's read with any other permission of it", () => {
    expect(togglePermission([], "documents.upload", true, allPermissions)).toEqual([
      "documents.upload",
      "documents.read",
    ]);
  });

  it("adds no read the catalog does not have", () => {
    expect(togglePermission([], "chat.ask", true, allPermissions)).toEqual(["chat.ask"]);
  });

  it("takes the rest of the area away with its read", () => {
    const granted = ["documents.read", "documents.upload", "documents.delete", "chat.ask"];

    expect(togglePermission(granted, "documents.read", false, allPermissions)).toEqual([
      "chat.ask",
    ]);
    expect(togglePermission(granted, "documents.upload", false, allPermissions)).toEqual([
      "documents.read",
      "documents.delete",
      "chat.ask",
    ]);
  });
});
