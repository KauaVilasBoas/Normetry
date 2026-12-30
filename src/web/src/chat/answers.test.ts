import { describe, expect, it } from "vitest";
import type { ConversationMessage } from "../api/chat";
import { untilReset } from "../copy";
import {
  quotaAfter,
  rateLimited,
  readEvents,
  streamAnswer,
  toClaim,
  toPart,
  toTurns,
} from "./answers";

const citation = {
  id: "cit-1",
  sourceTitle: "FDA Food Code",
  sourceVersion: "2026",
  language: "en",
  sectionPath: "3-501.16",
  text: "Food shall be maintained at 5°C (41°F) or less.",
  quote: "maintained at 5°C (41°F) or less",
  quoteStart: 14,
  quoteEnd: 46,
  officialUrl: "https://www.fda.gov/food/fda-food-code",
};

/** A body delivered in exactly these chunks. */
function body(...chunks: string[]) {
  const encoder = new TextEncoder();
  return new ReadableStream<Uint8Array>({
    start(controller) {
      chunks.forEach((chunk) => controller.enqueue(encoder.encode(chunk)));
      controller.close();
    },
  });
}

async function collect(stream: ReadableStream<Uint8Array>, idleMs?: number) {
  const events = [];
  for await (const event of readEvents(stream, idleMs)) events.push(event);
  return events;
}

describe("readEvents", () => {
  it("parses events split anywhere across chunks, CRLF included", async () => {
    const events = await collect(
      body(
        ": ping\r\n\r",
        "\nevent: cl",
        'aim\r\ndata: {"a":\r\ndata:1}\r\n',
        "\r\nid: 7\nevent: done\ndata: {}\n\n",
        "event: claim\ndata: incomplete",
      ),
    );

    expect(events).toEqual([
      { event: "claim", data: '{"a":\n1}' },
      { event: "done", data: "{}" },
    ]);
  });

  it("gives up when nothing arrives in time", async () => {
    const silent = new ReadableStream<Uint8Array>();

    await expect(collect(silent, 10)).rejects.toThrow();
  });
});

describe("streamAnswer", () => {
  const response = (text: string) => new Response(body(text));

  it("passes valid claims in order and ends with the final event", async () => {
    const claims: string[] = [];
    const languages: (string | undefined)[] = [];
    const first = { text: "First.", citations: [citation], language: "pt" };
    const end = await streamAnswer(
      response(
        `event: claim\ndata: ${JSON.stringify(first)}\n\n` +
          `event: note\ndata: ${JSON.stringify({ text: "Free text." })}\n\n` +
          `event: claim\ndata: ${JSON.stringify({ text: "No source.", citations: [] })}\n\n` +
          `event: claim\ndata: not json\n\n` +
          `event: claim\ndata: ${JSON.stringify({ text: "Second.", citations: [citation] })}\n\n` +
          "event: done\ndata: {}\n\n",
      ),
      (part, language) => {
        if (part.type === "claim") claims.push(part.text);
        languages.push(language);
      },
    );

    expect(claims).toEqual(["First.", "Second."]);
    expect(languages).toEqual(["pt", undefined]);
    expect(end).toBe("done");
  });

  it("passes the record events as parts, read now, and ends with what follows them", async () => {
    const parts: object[] = [];
    const tool = { tool: "list_establishments", title: "List establishments" };
    const before = Date.now();
    const end = await streamAnswer(
      response(
        `event: data\ndata: ${JSON.stringify({ id: "p-1", ...tool, result: [] })}\n\n` +
          `event: data\ndata: "not an object"\n\n` +
          `event: unavailable_data\ndata: ${JSON.stringify(tool)}\n\n` +
          `event: not_allowed\ndata: ${JSON.stringify({ tool: "latest_findings", title: 7 })}\n\n` +
          `event: chart\ndata: ${JSON.stringify(tool)}\n\n` +
          `event: refusal\ndata: ${JSON.stringify({ reason: "low_score" })}\n\n`,
      ),
      (part) => parts.push(part),
    );

    expect(parts).toEqual([
      { type: "data", ...tool, result: [], readAt: expect.any(String) as string },
      { type: "unavailable_data", ...tool },
      { type: "not_allowed", tool: "latest_findings", title: "" },
    ]);
    const { readAt } = parts[0] as { readAt: string };
    expect(Date.parse(readAt)).toBeGreaterThanOrEqual(before);
    expect(Date.parse(readAt)).toBeLessThanOrEqual(Date.now());
    expect(end).toBe("refusal");
  });

  it("reports a stream that ends without a final event as lost", async () => {
    await expect(streamAnswer(response(": ping\n\n"), () => {})).resolves.toBe("network");
  });
});

/** A document citation as the AI service sends it (chat-api.md). */
const documentCitation = {
  id: "cit-doc",
  sourceType: "document",
  sourceTitle: null,
  sourceVersion: null,
  officialUrl: null,
  documentId: "d-1",
  documentTitle: "Cold holding SOP",
  documentType: "Sop",
  documentVersion: 3,
  language: "en",
  sectionPath: "Page 1",
  text: "The walk-in must read 4°C (39°F) or less at every check.",
  quote: "must read 4°C (39°F) or less",
  quoteStart: 12,
  quoteEnd: 40,
};
const parsedDocument = {
  id: "cit-doc",
  sourceType: "document",
  documentId: "d-1",
  documentTitle: "Cold holding SOP",
  documentType: "Sop",
  documentVersion: 3,
  language: "en",
  sectionPath: "Page 1",
  text: documentCitation.text,
  quote: documentCitation.quote,
  quoteStart: 12,
  quoteEnd: 40,
};

describe("toClaim", () => {
  it("keeps only well-formed citations and drops links that are not web pages", () => {
    const claim = toClaim({
      text: "Hold cold food at 5 °C or below.",
      citations: [
        { ...citation, officialUrl: "javascript:alert(1)", extra: "ignored" },
        { id: "cit-2" },
      ],
    });

    expect(claim).toEqual({
      text: "Hold cold food at 5 °C or below.",
      citations: [{ ...citation, sourceType: "regulation", officialUrl: null }],
    });
  });

  it("reads a citation without sourceType as the regulation's, and a labelled one as is", () => {
    const claim = toClaim({
      text: "Hold cold food at 5 °C or below.",
      citations: [citation, { ...citation, id: "cit-3", sourceType: "regulation" }],
    });

    expect(claim?.citations.map((c) => [c.id, c.sourceType])).toEqual([
      ["cit-1", "regulation"],
      ["cit-3", "regulation"],
    ]);
  });

  it("keeps a document citation with its document fields, and nothing of the regulation's", () => {
    expect(toClaim({ text: "The SOP says 4 °C.", citations: [documentCitation] })).toEqual({
      text: "The SOP says 4 °C.",
      citations: [parsedDocument],
    });
  });

  it("reads a missing or blank title or type as none", () => {
    const untitled = { ...documentCitation, documentTitle: " ", documentType: undefined };

    expect(toClaim({ text: "Untitled.", citations: [untitled] })?.citations).toEqual([
      { ...parsedDocument, documentTitle: null, documentType: null },
    ]);
  });

  it("drops a document citation without its id or version, and an unknown source type", () => {
    const claim = toClaim({
      text: "Unchecked.",
      citations: [
        { ...documentCitation, documentId: undefined },
        { ...documentCitation, documentVersion: "3" },
        { ...citation, sourceType: "web" },
        { ...citation, sourceType: "regulation", sourceTitle: null },
      ],
    });

    expect(claim).toBeNull();
  });

  it("rejects a claim with no citation or no text", () => {
    expect(toClaim({ text: "Unchecked.", citations: [] })).toBeNull();
    expect(toClaim({ text: " ", citations: [citation] })).toBeNull();
    expect(toClaim("text")).toBeNull();
  });
});

describe("toPart", () => {
  it("shows a data part without a result as not available, and drops an unknown type", () => {
    const tool = { tool: "list_establishments", title: "List establishments" };

    expect(toPart("data", tool, "")).toEqual({ type: "unavailable_data", ...tool });
    expect(toPart("data", { ...tool, result: null }, "t")).toEqual({
      type: "data",
      ...tool,
      result: null,
      readAt: "t",
    });
    expect(toPart("chart", tool, "")).toBeNull();
    expect(toPart(undefined, tool, "")).toBeNull();
    expect(toPart("not_allowed", null, "")).toBeNull();
  });

  it("keeps only a proposal's reference, and drops one without an id", () => {
    const sent = {
      id: "a-1",
      tool: "start_inspection",
      title: "Start a simulated inspection",
      details: [{ label: "Establishment", value: "From the stream" }],
      status: "Confirmed",
      expiresAt: "2099-01-01T00:00:00Z",
    };

    expect(toPart("proposal", sent, "t")).toEqual({
      type: "proposal",
      id: "a-1",
      tool: "start_inspection",
      title: "Start a simulated inspection",
    });
    expect(toPart("proposal", { ...sent, id: " " }, "t")).toBeNull();
    expect(toPart("proposal", { ...sent, id: 7 }, "t")).toBeNull();
  });
});

describe("toPart, needs_target", () => {
  const tool = { tool: "set_document_expiry", title: "Set a document's expiry date" };

  it("keeps the candidates' non-blank titles, in order, and nothing else of them", () => {
    const candidates = [
      { id: "d-1", title: "Pest control certificate" },
      { title: " " },
      { title: 7 },
      null,
      "Cleaning SOP",
      { title: "Pest control certificate" },
    ];

    expect(toPart("needs_target", { ...tool, candidates, id: "x" }, "t")).toEqual({
      type: "needs_target",
      ...tool,
      candidates: ["Pest control certificate", "Pest control certificate"],
      count: 2,
      readAt: "t",
    });
    expect(toPart("needs_target", { ...tool, candidates: [] }, "t")).toEqual({
      type: "needs_target",
      ...tool,
      candidates: [],
      count: 0,
      readAt: "t",
    });
  });

  it("keeps only the count of a stored part, whose titles are not kept", () => {
    expect(toPart("needs_target", { ...tool, count: 4 }, "t")).toEqual({
      type: "needs_target",
      ...tool,
      candidates: null,
      count: 4,
      readAt: "t",
    });
    expect(toPart("needs_target", { ...tool, count: 0 }, "t")).toMatchObject({ count: 0 });
    for (const count of ["4", -1, 2.5, null])
      expect(toPart("needs_target", { ...tool, count }, "t")).toEqual({
        type: "unavailable_data",
        ...tool,
      });
  });

  it.each([[undefined], ["Pest control certificate"], [{ title: "One" }], [[{ id: "d-1" }, null]]])(
    "shows candidates %o as not available, never as nothing to apply to",
    (candidates) => {
      expect(toPart("needs_target", { ...tool, candidates }, "t")).toEqual({
        type: "unavailable_data",
        ...tool,
      });
    },
  );
});

describe("toTurns", () => {
  it("pairs questions with their answers and keeps only valid claims", () => {
    const messages = [
      { id: "m1", role: "assistant", kind: "answer", language: "en", claims: [], createdAt: "" },
      { id: "m2", role: "user", text: "How cold?", createdAt: "" },
      {
        id: "m3",
        role: "assistant",
        kind: "answer",
        language: "pt",
        claims: [
          { text: "5 °C.", citations: [citation] },
          { text: "Unchecked.", citations: [] },
        ],
        createdAt: "",
      },
      { id: "m4", role: "user", text: "And hot?", createdAt: "" },
    ] as ConversationMessage[];

    expect(toTurns(messages)).toEqual([
      {
        key: "m2",
        question: "How cold?",
        status: "done",
        parts: [
          {
            type: "claim",
            text: "5 °C.",
            citations: [{ ...citation, sourceType: "regulation" }],
          },
        ],
        language: "pt",
        live: false,
        attempt: 0,
      },
      { key: "m4", question: "And hot?", parts: [], live: false, attempt: 0 },
    ]);
  });

  it("reads an answer from its parts, in order, read when the message was created", () => {
    const createdAt = "2026-12-29T15:42:00+00:00";
    const tool = { tool: "list_establishments", title: "List establishments" };
    const claim = { text: "5 °C.", citations: [citation] };
    const messages = [
      { id: "m1", role: "user", text: "Which kitchens do we run?", createdAt },
      {
        id: "m2",
        role: "assistant",
        kind: "refusal",
        language: "en",
        claims: [{ text: "Only in claims.", citations: [citation] }],
        parts: [
          { type: "data", id: "p-1", ...tool, result: [{ name: "Cantina Aurora" }] },
          { type: "chart", ...tool },
          null,
          { type: "not_allowed", tool: "latest_findings", title: "Latest findings" },
          { type: "claim", ...claim },
          { type: "claim", text: "Unchecked.", citations: [] },
        ],
        createdAt,
      },
    ] as ConversationMessage[];

    expect(toTurns(messages)).toEqual([
      {
        key: "m1",
        question: "Which kitchens do we run?",
        status: "refusal",
        parts: [
          { type: "data", ...tool, result: [{ name: "Cantina Aurora" }], readAt: createdAt },
          { type: "not_allowed", tool: "latest_findings", title: "Latest findings" },
          { type: "claim", text: "5 °C.", citations: [{ ...citation, sourceType: "regulation" }] },
        ],
        language: "en",
        live: false,
        attempt: 0,
      },
    ]);
  });
});

describe("quota", () => {
  const now = Date.parse("2026-11-13T18:00:00Z");
  const known = { limit: 20, remaining: 5, resetsAt: "2026-11-14T00:00:00.000Z" };

  it("reads the RateLimit headers, and keeps what it knew without them", () => {
    const headers = {
      "RateLimit-Limit": "20",
      "RateLimit-Remaining": "4",
      "RateLimit-Reset": "60",
    };

    expect(quotaAfter(new Response(null, { headers }), known, now)).toEqual({
      limit: 20,
      remaining: 4,
      resetsAt: "2026-11-13T18:01:00.000Z",
    });
    expect(quotaAfter(new Response(null), known, now)).toBe(known);
  });

  it("knows none are left after a 429, until Retry-After", () => {
    const response = new Response(null, { status: 429, headers: { "Retry-After": "21600" } });

    expect(quotaAfter(response, undefined, now)).toEqual({
      limit: null,
      remaining: 0,
      resetsAt: "2026-11-14T00:00:00.000Z",
    });
  });

  it("tells the rate limit apart from the daily quota by the problem code", async () => {
    const problem = (status: number, code?: string) =>
      new Response(JSON.stringify({ status, code }), { status });

    expect(await rateLimited(problem(429, "rate_limited"))).toBe(true);
    expect(await rateLimited(problem(429, "chat.quota_exceeded"))).toBe(false);
    expect(await rateLimited(new Response(null, { status: 429 }))).toBe(false);
    expect(await rateLimited(problem(400, "rate_limited"))).toBe(false);
  });

  it("rounds the time until the reset up", () => {
    expect(untilReset(now + 5 * 3_600_000 + 60_000, now)).toBe("in 6 hours");
    expect(untilReset(now + 3_600_000, now)).toBe("in 1 hour");
    expect(untilReset(now + 61_000, now)).toBe("in 2 minutes");
    expect(untilReset(now + 1_000, now)).toBe("in 1 second");
  });
});
