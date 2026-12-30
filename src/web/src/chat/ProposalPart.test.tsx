import { configure, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { App } from "../App";
import { createAuth } from "../auth/session";
import {
  establishments,
  expectNoAxeViolations,
  fakeOidc,
  me,
  mockViewport,
  sseResponse,
  stubApi,
} from "../test/fakes";

// The chat has no hub; the inspection a confirmed card links to connects and stays quiet.
vi.mock("@microsoft/signalr", () => import("../test/signalr"));

// The polite region repeats what the card shows: queries by text look at the screen, `announced()`
// at the region.
configure({ defaultIgnore: "script, style, [aria-live] p" });

type Routes = Parameters<typeof stubApi>[0];

const storageKey = `normetry.establishment.${me.tenantId}.${me.userId}`;
const question = "Start an inspection, please.";
const summary = {
  id: "c-1",
  establishmentId: "e-lisboa",
  title: question,
  updatedAt: "2026-12-29T15:42:00",
};
const asked = { id: "m1", role: "user", text: question, createdAt: "" };

/** What the stream and a stored message carry: a reference and a fallback label. */
const part = { id: "a-1", tool: "start_inspection", title: "Start inspection (tool)" };
const title = "Start a simulated inspection";
const sentence =
  "Nothing has been done yet. If you confirm, Normetry does this in your name and records it in the audit trail.";
const footer = "You can confirm until Dec 29, 2099, 3:52 PM.";
const again = "Nothing was done. You can confirm again until Dec 29, 2099, 3:52 PM.";

/** The core's copy of the card: pending, expiring far ahead (local time). */
const card = (overrides: object = {}) => ({
  id: "a-1",
  action: "start_inspection",
  title,
  details: [
    { label: "Establishment", value: "Bistro Lisboa" },
    { label: "Regulation", value: "Regulation (EC) 852/2004" },
  ],
  status: "Pending",
  expiresAt: "2099-12-29T15:52:00",
  decidedAt: null,
  result: null,
  ...overrides,
});
const confirmed = (overrides: object = {}) =>
  card({
    status: "Confirmed",
    decidedAt: "2026-12-29T15:45:00",
    result: { kind: "inspection", id: "i-1", establishmentId: "e-lisboa" },
    ...overrides,
  });
const cancelled = card({ status: "Cancelled", decidedAt: "2026-12-29T15:46:00" });

const passage = "Os alimentos devem ser conservados sob refrigeração.";
const claim = {
  text: "Keep cold foods under refrigeration at all times.",
  language: "en",
  citations: [
    {
      id: "cit-1",
      sourceTitle: "Anvisa RDC 216/2004",
      sourceVersion: "2004",
      language: "pt",
      sectionPath: "4.8.15",
      text: passage,
      quote: passage,
      quoteStart: 0,
      quoteEnd: passage.length,
      officialUrl: null,
    },
  ],
};

const cards = "/pending-actions?conversationId=c-1";
const confirmRoute = "POST /pending-actions/a-1/confirm";
const cancelRoute = "POST /pending-actions/a-1/cancel";
const problem = (status: number, code: string, headers?: Record<string, string>) => ({
  status,
  body: { code },
  headers,
});
const never = () => new Promise<Response>(() => {});
const offline = () => Promise.reject(new TypeError("Failed to fetch"));

function renderChat(routes: Routes, { path = "/conversations/c-1", width = 1280 } = {}) {
  mockViewport(width);
  localStorage.setItem(storageKey, "e-lisboa");
  window.history.replaceState(null, "", path);
  const fetch = stubApi({
    "/me": { body: me },
    "/establishments": { body: establishments },
    "/ai/conversations": { body: [summary] },
    "/chat/quota": { body: { limit: 20, remaining: 12, resetsAt: "2026-12-30T00:00:00Z" } },
    ...routes,
  });
  render(<App auth={createAuth(fakeOidc().oidc)} />);
  return fetch;
}

/** A reopened conversation whose stored answer holds the card. */
function openStored(routes: Routes, options?: { width?: number; parts?: unknown[] }) {
  const answer = {
    id: "m2",
    role: "assistant",
    kind: "answer",
    language: "en",
    claims: [],
    parts: options?.parts ?? [{ type: "proposal", ...part }],
    createdAt: "2026-12-29T15:42:00",
  };
  return renderChat(
    { "/ai/conversations/c-1": { body: { ...summary, messages: [asked, answer] } }, ...routes },
    options,
  );
}

/** A new conversation whose answer streams from the returned response. */
async function askLive(routes: Routes) {
  const stream = sseResponse();
  const fetch = renderChat(
    {
      "POST /ai/establishments/e-lisboa/conversations": {
        status: 201,
        body: { ...summary, title: null },
      },
      "POST /ai/establishments/e-lisboa/conversations/c-1/messages": () =>
        Promise.resolve(stream.response),
      ...routes,
    },
    { path: "/ask" },
  );
  await userEvent.type(
    await screen.findByRole("textbox", { name: "Your question" }),
    `${question}{Enter}`,
  );
  return { stream, fetch };
}

const group = (name = title) => screen.findByRole("group", { name: `Proposed action ${name}` });
const button = (name: string) => screen.getByRole("button", { name });
const announced = () =>
  [...document.querySelectorAll("[aria-live='polite'] p")].map((line) => line.textContent);
const calls = (fetch: ReturnType<typeof stubApi>, path: string, method?: string) =>
  fetch.mock.calls.filter(
    ([input, init]) => input === `/api${path}` && (!method || init?.method === method),
  );
/** The status row or note that names itself by this title (the notice, which takes focus). */
const notice = (text: string) => screen.getByText(text).closest("[tabindex='-1']");

describe("a live card", () => {
  it("shows only its place until the core's read answers, then the core's own copy", async () => {
    let answer!: (response: Response) => void;
    const { stream, fetch } = await askLive({
      [cards]: () => new Promise<Response>((resolve) => (answer = resolve)),
    });

    stream.send("proposal", { ...part, details: [{ label: "Planted", value: "From the stream" }] });
    stream.send("done", {});

    const placeholder = await group(part.title);
    expect(placeholder).toHaveAttribute("aria-busy", "true");
    expect(placeholder).toHaveClass("bg-inset", "motion-safe:animate-fade-in");
    expect(within(placeholder).getByText("Checking the current status…")).toBeVisible();
    expect(within(placeholder).queryByRole("button")).toBeNull();
    expect(within(placeholder).queryByRole("term")).toBeNull();
    expect(screen.queryByText("From the stream")).toBeNull();
    expect(screen.getByRole("textbox", { name: "Your question" })).toHaveFocus();
    expect(announced().join(" ")).not.toMatch(/Proposed action|Checking the current status/);
    // A card alone is a complete answer.
    expect(screen.queryByText(/There isn't enough basis/)).toBeNull();
    await expectNoAxeViolations();

    answer(new Response(JSON.stringify([card()])));

    const shown = await group();
    expect(shown).toHaveAttribute("aria-busy", "false");
    expect(shown).toHaveAccessibleDescription(footer);
    expect(within(shown).getByText("Bistro Lisboa")).toBeVisible();
    expect(
      within(shown)
        .getAllByRole("term")
        .map((term) => term.textContent),
    ).toEqual(["Establishment", "Regulation"]);
    expect(within(shown).getByText(sentence)).toBeVisible();
    expect(screen.queryByText(part.title)).toBeNull();
    const [cancel, confirm] = within(shown).getAllByRole("button");
    expect(cancel).toHaveAccessibleName("Cancel");
    expect(confirm).toHaveAccessibleName("Start inspection");
    expect(confirm).toHaveAccessibleDescription(sentence);
    expect(confirm).toHaveClass("bg-mint", "text-on-mint");
    // Neither the card nor its copy takes focus, and Enter in the composer confirms nothing.
    const composer = screen.getByRole("textbox", { name: "Your question" });
    expect(composer).toHaveFocus();
    await userEvent.keyboard("{Enter}");
    await userEvent.tab({ shift: true });
    expect(confirm).toHaveFocus();
    await userEvent.tab({ shift: true });
    expect(cancel).toHaveFocus();
    expect(calls(fetch, "/pending-actions/a-1/confirm")).toHaveLength(0);
    expect(
      announced().filter(
        (line) =>
          line ===
          `Proposed action: ${title}. Nothing has been done yet. Confirm or cancel it in the conversation.`,
      ),
    ).toHaveLength(1);
    await expectNoAxeViolations();
  });

  it("says that its status could not be loaded, and Try again never lands on Confirm", async () => {
    const { stream } = await askLive({ [cards]: [{ status: 400 }, { body: [card()] }] });

    stream.send("proposal", part);
    stream.send("done", {});

    const unknown = "Couldn't load this action's current status.";
    expect(await screen.findByText(unknown)).toBeVisible();
    const shown = await group(part.title);
    expect(within(shown).getByText("Check your connection and try again.")).toBeVisible();
    expect(within(shown).queryByRole("button", { name: /Cancel|Start|Confirm/ })).toBeNull();
    expect(announced()).toEqual(
      expect.arrayContaining([unknown, "Check your connection and try again."]),
    );
    await expectNoAxeViolations();

    const retry = within(shown).getByRole("button", { name: "Try again" });
    retry.focus();
    await userEvent.keyboard("{Enter}");

    await waitFor(() => expect(screen.getByText(sentence)).toHaveFocus());
    expect(button("Start inspection")).not.toHaveFocus();
    expect(screen.queryByRole("button", { name: "Try again" })).toBeNull();
  });

  it("reads the conversation's cards again when another one arrives", async () => {
    const second = { ...part, id: "a-2" };
    const fetch = openStored({
      [cards]: [{ body: [cancelled] }, { body: [cancelled, card({ id: "a-2" })] }],
      "POST /ai/establishments/e-lisboa/conversations/c-1/messages": () => {
        const stream = sseResponse();
        // The claim reveals word by word, so the card is drawn after the read has answered.
        stream.send("claim", claim);
        stream.send("proposal", second);
        stream.send("done", {});
        return Promise.resolve(stream.response);
      },
    });
    expect(await screen.findByText("Cancelled. Nothing was done.")).toBeVisible();

    await userEvent.type(screen.getByRole("textbox", { name: "Your question" }), "Again{Enter}");

    expect(await screen.findByRole("button", { name: "Start inspection" })).toBeVisible();
    expect(calls(fetch, cards)).toHaveLength(2);
    expect(screen.getAllByRole("group", { name: `Proposed action ${title}` })).toHaveLength(2);
    await waitFor(() =>
      expect(announced().filter((line) => line?.startsWith("Proposed action:"))).toEqual([
        `Proposed action: ${title}. Nothing has been done yet. Confirm or cancel it in the conversation.`,
      ]),
    );
  });
});

describe("a reopened conversation", () => {
  it("shows a stored card as the core has it now, quietly, and it can be confirmed", async () => {
    const fetch = openStored({
      [cards]: { body: [card()] },
      [confirmRoute]: { body: confirmed() },
    });

    const shown = await group();
    expect(shown).not.toHaveClass("motion-safe:animate-fade-in");
    expect(within(shown).getByText(footer)).toBeVisible();
    expect(announced()).toEqual([]);
    expect(calls(fetch, cards)).toHaveLength(1);
    expect(document.activeElement).not.toBe(button("Start inspection"));

    await userEvent.click(button("Start inspection"));

    const done = "Confirmed. The inspection was requested.";
    await waitFor(() => expect(notice(done)).toHaveFocus());
    expect(within(shown).getByText("You confirmed this on Dec 29, 2026, 3:45 PM.")).toBeVisible();
    expect(within(shown).getByText("Bistro Lisboa")).toBeVisible();
    expect(within(shown).queryByRole("button")).toBeNull();
    expect(within(shown).queryByText(sentence)).toBeNull();
    expect(within(shown).queryByText(footer)).toBeNull();
    expect(shown).not.toHaveAccessibleDescription();
    expect(screen.getByText(done).parentElement?.parentElement?.querySelector("svg")).toHaveClass(
      "text-mint",
    );
    expect(announced()).toEqual([done]);
    // The card's id is the only input: no body, and nothing about the tenant or establishment.
    const [[, init]] = calls(fetch, "/pending-actions/a-1/confirm", "POST");
    expect(init?.body).toBeUndefined();
    await expectNoAxeViolations();

    await userEvent.tab();
    const link = within(shown).getByRole("link", { name: "View inspection" });
    expect(link).toHaveFocus();
    expect(link).toHaveAttribute("href", "/inspections/i-1");
  });

  it("shows the placeholder while the read is on its way", async () => {
    openStored({ [cards]: never });

    const shown = await group(part.title);
    expect(shown).toHaveAttribute("aria-busy", "true");
    expect(within(shown).getByText("Checking the current status…")).toBeVisible();
    expect(within(shown).queryByRole("button")).toBeNull();
    expect(announced()).toEqual([]);
  });

  it("offers Try again on every card when the read fails, and says nothing", async () => {
    openStored(
      { [cards]: { status: 400 } },
      {
        parts: [
          { type: "proposal", ...part },
          { type: "proposal", ...part, id: "a-2" },
        ],
      },
    );

    expect(await screen.findAllByText("Couldn't load this action's current status.")).toHaveLength(
      2,
    );
    expect(screen.getAllByRole("button", { name: "Try again" })).toHaveLength(2);
    expect(screen.queryByRole("button", { name: /Cancel|Start|Confirm/ })).toBeNull();
    expect(announced()).toEqual([]);
  });

  it.each([
    [
      "Cancelled",
      cancelled,
      "Cancelled. Nothing was done.",
      "You cancelled this on Dec 29, 2026, 3:46 PM.",
    ],
    [
      "Expired",
      card({ status: "Expired", expiresAt: "2026-12-29T15:52:00" }),
      "Expired. Nothing was done.",
      "It wasn't confirmed by Dec 29, 2026, 3:52 PM. Ask again if you still want it.",
    ],
    [
      "pending past its expiry",
      card({ expiresAt: "2026-12-29T15:52:00" }),
      "Expired. Nothing was done.",
      "It wasn't confirmed by Dec 29, 2026, 3:52 PM. Ask again if you still want it.",
    ],
    [
      "missing from the read",
      card({ id: "a-9" }),
      "This action is no longer available.",
      "Nothing was done.",
    ],
    [
      "of a status the web does not know",
      card({ status: "Held" }),
      "This action is no longer available.",
      undefined,
    ],
  ])("shows a card that is %s with no control", async (_, sent, row, line) => {
    openStored({ [cards]: { body: [sent] } });

    expect(await screen.findByText(row)).toBeVisible();
    const shown = await screen.findByRole("group", { name: /^Proposed action/ });
    if (line) expect(within(shown).getByText(line)).toBeVisible();
    // A status the web does not know may have done something.
    else expect(within(shown).queryByText("Nothing was done.")).toBeNull();
    expect(within(shown).queryByRole("button")).toBeNull();
    expect(within(shown).queryByRole("link")).toBeNull();
    expect(within(shown).queryByText(sentence)).toBeNull();
    expect(screen.queryByRole("status")).toBeNull();
    expect(announced()).toEqual([]);
    await expectNoAxeViolations();
  });

  it("leaves out the time line when the decision's time is missing", async () => {
    openStored({ [cards]: { body: [card({ status: "Cancelled" })] } });

    expect(await screen.findByText("Cancelled. Nothing was done.")).toBeVisible();
    expect(screen.queryByText(/You cancelled this on/)).toBeNull();
  });

  it("links a confirmed card only to an inspection the user can open here", async () => {
    openStored({
      "/me": {
        body: { ...me, permissions: me.permissions.filter((p) => p !== "inspections.read") },
      },
      [cards]: { body: [confirmed()] },
    });

    expect(await screen.findByText("Confirmed. The inspection was requested.")).toBeVisible();
    expect(screen.queryByRole("link", { name: "View inspection" })).toBeNull();
    expect(screen.queryByText(/another establishment/)).toBeNull();
  });

  it("says a confirmed inspection belongs to another establishment", async () => {
    openStored({
      [cards]: {
        body: [
          confirmed({ result: { kind: "inspection", id: "i-1", establishmentId: "e-sao-paulo" } }),
        ],
      },
    });

    expect(
      await screen.findByText(
        "It belongs to another establishment. Switch to it to open the inspection.",
      ),
    ).toBeVisible();
    expect(screen.queryByRole("link", { name: "View inspection" })).toBeNull();
  });

  it("shows text from the core literally, and nothing it does not know as a control", async () => {
    const html = '<img src=x onerror="alert(1)"><a href="https://evil.example">Start</a>';
    const url = "https://evil.example/confirm";
    openStored({
      [cards]: {
        body: [
          card({
            action: "constructor",
            title: html,
            details: [{ label: html, value: url }, { label: "Dropped", value: 7 }, "not a row"],
          }),
        ],
      },
      [confirmRoute]: {
        body: card({
          action: "constructor",
          title: " ",
          status: "Confirmed",
          decidedAt: "2026-12-29T15:45:00",
          result: { kind: "export", id: "x-1", establishmentId: "e-lisboa" },
        }),
      },
    });

    const shown = await group(html);
    expect(within(shown).getAllByText(html)).toHaveLength(2);
    expect(within(shown).getByText(url)).toBeVisible();
    expect(within(shown).queryByText("Dropped")).toBeNull();
    expect(shown.querySelector("img, a")).toBeNull();
    // An action the web does not know: the generic verb.
    await userEvent.click(within(shown).getByRole("button", { name: "Confirm" }));

    // A blank title, and a result the web does not know: no link.
    expect(await screen.findByText("Confirmed.")).toBeVisible();
    expect(await group("Action")).toBeVisible();
    expect(screen.queryByRole("link", { name: "View inspection" })).toBeNull();
  });

  it("stacks the buttons at 360px, Cancel first, with nothing to scroll", async () => {
    openStored({ [cards]: { body: [card()] } }, { width: 360 });

    const shown = await group();
    const [cancel, confirm] = within(shown).getAllByRole("button");
    expect(cancel).toHaveAccessibleName("Cancel");
    expect(confirm).toHaveAccessibleName("Start inspection");
    expect(cancel.parentElement).toHaveClass("flex-col", "sm:flex-row", "sm:justify-end");
    expect(shown.querySelector(".overflow-auto, [tabindex='0']")).toBeNull();
    await expectNoAxeViolations();
  });
});

describe("confirming and cancelling", () => {
  it("sends one request however often Confirm is pressed, and keeps focus while working", async () => {
    let answer!: (response: Response) => void;
    const fetch = openStored({
      [cards]: { body: [card()] },
      [confirmRoute]: () => new Promise<Response>((resolve) => (answer = resolve)),
    });
    const shown = await group();
    const confirm = button("Start inspection");

    confirm.focus();
    await userEvent.keyboard("{Enter}");
    await userEvent.keyboard("{Enter}");
    await userEvent.click(button("Cancel"));

    const working = button("Starting…");
    expect(working).toBe(confirm);
    expect(working).toHaveAttribute("aria-disabled", "true");
    expect(working).not.toBeDisabled();
    expect(button("Cancel")).toHaveAttribute("aria-disabled", "true");
    expect(button("Cancel")).toHaveClass("opacity-50");
    expect(working).not.toHaveClass("opacity-50");
    expect(shown).toHaveAttribute("aria-busy", "true");
    expect(calls(fetch, "/pending-actions/a-1/confirm")).toHaveLength(1);
    expect(calls(fetch, "/pending-actions/a-1/cancel")).toHaveLength(0);
    await expectNoAxeViolations();

    answer(new Response(JSON.stringify(confirmed())));

    expect(await screen.findByText("Confirmed. The inspection was requested.")).toBeVisible();
    expect(shown).toHaveAttribute("aria-busy", "false");
  });

  it("stays confirmed when a read served before the confirm lands after it", async () => {
    let answerRead!: (response: Response) => void;
    openStored({
      [cards]: [
        { body: [card()] },
        () => new Promise<Response>((resolve) => (answerRead = resolve)),
      ],
      [confirmRoute]: { body: confirmed() },
      "POST /ai/establishments/e-lisboa/conversations/c-1/messages": () => {
        const stream = sseResponse();
        stream.send("proposal", { ...part, id: "a-2" });
        stream.send("done", {});
        return Promise.resolve(stream.response);
      },
    });
    await group();
    // A second card arrives: the cards are read again, and that read is still on its way.
    await userEvent.type(screen.getByRole("textbox", { name: "Your question" }), "Again{Enter}");
    await waitFor(() => expect(answerRead).toBeDefined());

    await userEvent.click(button("Start inspection"));
    const done = "Confirmed. The inspection was requested.";
    expect(await screen.findByText(done)).toBeVisible();
    // The core served the read before the confirm committed: the first card is still Pending in it.
    answerRead(new Response(JSON.stringify([card(), card({ id: "a-2", title: "Second card" })])));

    const second = await group("Second card");
    expect(within(second).getByRole("button", { name: "Start inspection" })).toBeVisible();
    expect(screen.getByText(done)).toBeVisible();
    expect(screen.getAllByRole("button", { name: "Start inspection" })).toHaveLength(1);
    expect(screen.getAllByRole("button", { name: "Cancel" })).toHaveLength(1);
  });

  it("cancels, and focus lands on the status row", async () => {
    let answer!: (response: Response) => void;
    const fetch = openStored({
      [cards]: { body: [card()] },
      [cancelRoute]: () => new Promise<Response>((resolve) => (answer = resolve)),
    });
    await group();

    button("Cancel").focus();
    await userEvent.keyboard("{Enter}");

    expect(button("Cancelling…")).toHaveFocus();
    expect(button("Start inspection")).toHaveAttribute("aria-disabled", "true");
    answer(new Response(JSON.stringify(cancelled)));

    const row = "Cancelled. Nothing was done.";
    await waitFor(() => expect(notice(row)).toHaveFocus());
    expect(screen.getByText("You cancelled this on Dec 29, 2026, 3:46 PM.")).toBeVisible();
    expect(screen.queryByRole("button", { name: /Cancel|Start/ })).toBeNull();
    expect(announced()).toEqual([row]);
    const [[, init]] = calls(fetch, "/pending-actions/a-1/cancel", "POST");
    expect(init?.body).toBeUndefined();
  });

  it.each([
    [
      problem(409, "inspection_running"),
      "An inspection is running.",
      "You can run another one when it finishes.",
    ],
    [
      problem(429, "inspection_quota", { "Retry-After": "7200" }),
      "Your organization has run all of today's inspections.",
      "You can run another inspection in 2 hours.",
    ],
    [
      problem(409, "inspection_capacity"),
      "Your organization is running as many inspections as it can at once.",
      "You can run one here when an inspection of another establishment finishes.",
    ],
    [
      problem(409, "no_indexed_documents"),
      "This establishment has no indexed documents yet.",
      "An inspection checks the establishment's own documents. Upload SOPs, logs or reports, and run it once at least one is indexed.",
    ],
    [
      problem(429, "rate_limited", { "Retry-After": "3" }),
      "Too many requests right now.",
      "Try again in 3 seconds.",
    ],
    [problem(409, "something_new"), "Normetry refused this action.", undefined],
  ])(
    "keeps the card pending after the refusal %o, and Confirm asks again",
    async (refusal, head, line) => {
      const fetch = openStored({
        [cards]: { body: [card()] },
        [confirmRoute]: [refusal, { body: confirmed() }],
      });
      const shown = await group();
      const confirm = button("Start inspection");

      confirm.focus();
      await userEvent.keyboard("{Enter}");

      expect(await within(shown).findByText(head)).toBeVisible();
      const lines = line === undefined ? [again] : [line, again];
      lines.forEach((text) => expect(within(shown).getByText(text)).toBeVisible());
      expect(confirm).toHaveFocus();
      expect(confirm).toHaveAttribute("aria-disabled", "false");
      expect(confirm).toHaveAccessibleDescription([head, ...lines, sentence].join(" "));
      expect(button("Cancel")).toBeVisible();
      expect(within(shown).getByText(footer)).toBeVisible();
      expect(within(shown).queryByRole("button", { name: "Try again" })).toBeNull();
      expect(screen.queryByRole("alert")).toBeNull();
      expect(announced()).toEqual([head, ...lines]);
      expect(calls(fetch, cards)).toHaveLength(1);
      await expectNoAxeViolations();

      await userEvent.keyboard("{Enter}");

      expect(await screen.findByText("Confirmed. The inspection was requested.")).toBeVisible();
      expect(within(shown).queryByText(head)).toBeNull();
      expect(calls(fetch, "/pending-actions/a-1/confirm")).toHaveLength(2);
    },
  );

  it("removes Confirm when the profile no longer allows it, and keeps Cancel", async () => {
    openStored({
      [cards]: { body: [card()] },
      [confirmRoute]: problem(403, "permission.denied"),
      [cancelRoute]: { body: cancelled },
    });
    const shown = await group();

    button("Start inspection").focus();
    await userEvent.keyboard("{Enter}");

    const head = "Your profile no longer allows this action.";
    const line = "Nothing was done. An administrator can change that in Settings › Profiles.";
    await waitFor(() => expect(notice(head)).toHaveFocus());
    expect(within(shown).getByText(line)).toBeVisible();
    expect(within(shown).queryByText(again)).toBeNull();
    expect(within(shown).queryByRole("button", { name: "Start inspection" })).toBeNull();
    expect(within(shown).queryByRole("link")).toBeNull();
    // What is about confirming goes with Confirm.
    expect(within(shown).queryByText(sentence)).toBeNull();
    expect(within(shown).queryByText(footer)).toBeNull();
    expect(shown).not.toHaveAccessibleDescription();
    expect(announced()).toEqual([head, line]);
    await expectNoAxeViolations();

    await userEvent.tab();
    expect(button("Cancel")).toHaveFocus();
    await userEvent.keyboard("{Enter}");

    await waitFor(() => expect(notice("Cancelled. Nothing was done.")).toHaveFocus());
  });

  it.each([
    ["the network fails", offline],
    ["the core answers 5xx", { status: 503 }],
  ])("reads the cards first when %s, and shows what the core says", async (_, failure) => {
    const fetch = openStored({
      [cards]: [{ body: [card()] }, { body: [confirmed()] }],
      [confirmRoute]: failure,
    });
    await group();

    await userEvent.click(button("Start inspection"));

    expect(await screen.findByText("Confirmed. The inspection was requested.")).toBeVisible();
    expect(screen.queryByText("Couldn't reach Normetry.")).toBeNull();
    expect(calls(fetch, cards)).toHaveLength(2);
  });

  it.each([
    ["the network fails", offline],
    ["the core answers 5xx", { status: 503 }],
  ])("says it could not be reached when %s and the card is still pending", async (_, failure) => {
    const fetch = openStored({ [cards]: { body: [card()] }, [confirmRoute]: failure });
    const shown = await group();
    const confirm = button("Start inspection");

    confirm.focus();
    await userEvent.keyboard("{Enter}");

    const head = "Couldn't reach Normetry.";
    const line = "This may not have gone through. Check your connection and try again.";
    expect(await within(shown).findByText(head)).toBeVisible();
    expect(calls(fetch, cards)).toHaveLength(2);
    expect(confirm).toHaveFocus();
    expect(confirm).toHaveAccessibleDescription([head, line, sentence].join(" "));
    expect(button("Cancel")).toBeVisible();
    expect(announced()).toEqual([head, line]);
  });

  it.each([
    ["confirm", "Start inspection", confirmRoute],
    ["cancel", "Cancel", cancelRoute],
  ])(
    "says it could not be reached when the read after a failed %s fails too",
    async (_, name, route) => {
      openStored({ [cards]: [{ body: [card()] }, offline], [route]: offline });
      const shown = await group();
      const pressed = button(name);

      pressed.focus();
      await userEvent.keyboard("{Enter}");

      const head = "Couldn't reach Normetry.";
      const line = "This may not have gone through. Check your connection and try again.";
      expect(await within(shown).findByText(head)).toBeVisible();
      expect(within(shown).getByText(line)).toBeVisible();
      expect(within(shown).queryByText(again)).toBeNull();
      expect(pressed).toHaveFocus();
      expect(button("Cancel")).toBeVisible();
      expect(button("Start inspection")).toBeVisible();
      expect(within(shown).getByText("Bistro Lisboa")).toBeVisible();
      expect(announced()).toEqual([head, line]);
      await expectNoAxeViolations();
    },
  );

  it.each([
    ["pending_action.already_decided", cancelled, "Cancelled. Nothing was done."],
    [
      "pending_action.expired",
      card({ status: "Expired", expiresAt: "2026-12-29T15:52:00" }),
      "Expired. Nothing was done.",
    ],
  ])("shows the core's status, not an error, after %s", async (code, now, row) => {
    openStored({
      [cards]: [{ body: [card()] }, { body: [now] }],
      [confirmRoute]: problem(409, code),
    });
    await group();

    button("Start inspection").focus();
    await userEvent.keyboard("{Enter}");

    await waitFor(() => expect(notice(row)).toHaveFocus());
    expect(screen.queryByText("Normetry refused this action.")).toBeNull();
    expect(screen.queryByRole("button", { name: /Cancel|Start/ })).toBeNull();
    expect(announced()).toHaveLength(1);
  });

  it("says the action is no longer available after a 404", async () => {
    openStored({
      [cards]: { body: [card()] },
      [cancelRoute]: problem(404, "pending_action.not_found"),
    });
    const shown = await group();

    await userEvent.click(button("Cancel"));

    expect(await screen.findByText("This action is no longer available.")).toBeVisible();
    expect(within(shown).getByText("Bistro Lisboa")).toBeVisible();
    expect(within(shown).queryByRole("button")).toBeNull();
    expect(announced()).toEqual(["This action is no longer available."]);
  });

  it("flips to expired once, at its expiry, and moves focus off the button", async () => {
    const expiresAt = new Date(Date.now() + 700).toISOString();
    openStored({ [cards]: { body: [card({ expiresAt })] } });
    await group();

    button("Start inspection").focus();

    const row = "Expired. Nothing was done.";
    await waitFor(() => expect(notice(row)).toHaveFocus(), { timeout: 3000 });
    expect(screen.queryByRole("button", { name: /Cancel|Start/ })).toBeNull();
    expect(announced()).toEqual([`“${title}” expired. Nothing was done.`]);
    await expectNoAxeViolations();
  });
});

describe("an action that could not be prepared", () => {
  it("says so in its own words, and keeps the records line for a read", async () => {
    openStored(
      {},
      {
        parts: [
          { type: "unavailable_data", tool: "start_inspection", title },
          { type: "unavailable_data", tool: "list_establishments", title: "List establishments" },
          { type: "not_allowed", tool: "start_inspection", title },
        ],
      },
    );

    expect(await screen.findByText(`“${title}” isn't available right now.`)).toBeVisible();
    expect(
      screen.getByText(
        "The action couldn't be prepared. Nothing was done. Ask again in a few minutes.",
      ),
    ).toBeVisible();
    expect(
      screen.getByText("Your organization's records couldn't be read. Ask again in a few minutes."),
    ).toBeVisible();
    expect(screen.getByText(`Your profile doesn't allow “${title}”.`)).toBeVisible();
    expect(screen.queryByRole("group", { name: /^Proposed action/ })).toBeNull();
  });
});

describe("actions on a document, a finding and an action item", () => {
  const variants = [
    {
      action: "set_document_expiry",
      title: "Set a document's expiry date",
      details: [
        { label: "Document", value: "Pest control certificate" },
        { label: "Current expiry", value: "Dec 31, 2026" },
        { label: "New expiry", value: "Mar 31, 2027" },
      ],
      confirm: "Save expiry date",
      working: "Saving…",
      result: { kind: "document", id: "d-1", establishmentId: "e-lisboa" },
      done: "Confirmed. The expiry date was saved.",
      link: "Open document",
      href: "/documents/d-1",
      icon: "svg.lucide-file-text",
      needs: "documents.read",
      elsewhere: "It belongs to another establishment. Switch to it to open the document.",
    },
    {
      action: "review_finding",
      title: "Review a finding",
      details: [
        { label: "Finding", value: "Hand washing sink is blocked" },
        { label: "Verdict", value: "Non-compliant" },
        { label: "Severity", value: "Major" },
        { label: "Decision", value: "Accept" },
      ],
      confirm: "Save review",
      working: "Saving…",
      result: { kind: "finding", id: "f-1", establishmentId: "e-lisboa", inspectionId: "i-7" },
      done: "Confirmed. The review was saved.",
      link: "View inspection",
      href: "/inspections/i-7",
      icon: "svg.lucide-clipboard-check",
      needs: "inspections.read",
      elsewhere: "It belongs to another establishment. Switch to it to open the inspection.",
    },
    {
      action: "set_action_item_status",
      title: "Update an action item",
      details: [
        { label: "Action", value: "Calibrate the probe thermometer" },
        { label: "Current status", value: "Open" },
        { label: "New status", value: "Done" },
      ],
      confirm: "Update action",
      working: "Updating…",
      result: { kind: "action_item", id: "ai-1", establishmentId: "e-lisboa", inspectionId: "i-7" },
      done: "Confirmed. The action was updated.",
      link: "View inspection",
      href: "/inspections/i-7",
      icon: "svg.lucide-clipboard-check",
      needs: "inspections.read",
      elsewhere: "It belongs to another establishment. Switch to it to open the inspection.",
    },
  ];
  const pending = ({ action, title, details }: (typeof variants)[number]) =>
    card({ action, title, details });
  const decided = (variant: (typeof variants)[number], result: object = variant.result) =>
    confirmed({ ...pending(variant), status: "Confirmed", result });
  const [expiry, review] = variants;

  it.each(variants)(
    "names Confirm for $action, and links the confirmed card to its record",
    async (variant) => {
      let answer!: (response: Response) => void;
      openStored({
        [cards]: { body: [pending(variant)] },
        [confirmRoute]: () => new Promise<Response>((resolve) => (answer = resolve)),
      });

      const shown = await group(variant.title);
      const [cancel, confirm] = within(shown).getAllByRole("button");
      expect(cancel).toHaveAccessibleName("Cancel");
      expect(confirm).toHaveAccessibleName(variant.confirm);
      expect(
        within(shown)
          .getAllByRole("term")
          .map((term) => term.textContent),
      ).toEqual(variant.details.map(({ label }) => label));
      await expectNoAxeViolations();

      confirm.focus();
      await userEvent.keyboard("{Enter}");
      expect(button(variant.working)).toBe(confirm);
      answer(new Response(JSON.stringify(decided(variant))));

      await waitFor(() => expect(notice(variant.done)).toHaveFocus());
      expect(within(shown).getByText(variant.details[0].value)).toBeVisible();
      expect(within(shown).queryByRole("button")).toBeNull();
      expect(announced()).toEqual([variant.done]);
      const link = within(shown).getByRole("link", { name: variant.link });
      expect(link).toHaveAttribute("href", variant.href);
      expect(link.querySelector(variant.icon)).toHaveAttribute("aria-hidden", "true");
      await expectNoAxeViolations();
    },
  );

  it.each(variants)(
    "links $action's result only with its read permission and in its establishment",
    async (variant) => {
      const elsewhere = { ...variant.result, establishmentId: "e-sao-paulo" };
      openStored({
        "/me": {
          body: { ...me, permissions: me.permissions.filter((name) => name !== variant.needs) },
        },
        [cards]: { body: [decided(variant, elsewhere)] },
      });

      expect(await screen.findByText(variant.done)).toBeVisible();
      expect(screen.queryByRole("link", { name: variant.link })).toBeNull();
      expect(screen.queryByText(/another establishment/)).toBeNull();
    },
  );

  it.each(variants)("says $action's result belongs to another establishment", async (variant) => {
    openStored({
      [cards]: { body: [decided(variant, { ...variant.result, establishmentId: "e-sao-paulo" })] },
    });

    expect(await screen.findByText(variant.elsewhere)).toBeVisible();
    expect(screen.queryByRole("link", { name: variant.link })).toBeNull();
  });

  it.each(["finding", "action_item"])(
    "shows no link and no line for a %s result without its inspection",
    async (kind) => {
      openStored({
        [cards]: {
          body: [
            decided(review, { kind, id: "x-1", establishmentId: "e-sao-paulo", inspectionId: 7 }),
          ],
        },
      });

      expect(await screen.findByText(/^Confirmed\. The .+ was (saved|updated)\.$/)).toBeVisible();
      const shown = await group(review.title);
      expect(within(shown).queryByRole("link")).toBeNull();
      expect(within(shown).queryByText(/another establishment/)).toBeNull();
    },
  );

  it("keeps Confirm after inspection_not_completed, with the reason and confirm again", async () => {
    openStored({
      [cards]: { body: [pending(review)] },
      [confirmRoute]: problem(409, "inspection_not_completed"),
    });
    const shown = await group(review.title);
    const confirm = button("Save review");

    confirm.focus();
    await userEvent.keyboard("{Enter}");

    const head = "This inspection can't be reviewed right now.";
    const line = "Findings and actions can be changed only once the inspection has completed.";
    expect(await within(shown).findByText(head)).toBeVisible();
    expect(within(shown).getByText(line)).toBeVisible();
    expect(within(shown).getByText(again)).toBeVisible();
    expect(confirm).toHaveFocus();
    expect(confirm).toHaveAccessibleDescription([head, line, again, sentence].join(" "));
    expect(within(shown).getByText(footer)).toBeVisible();
    expect(announced()).toEqual([head, line, again]);
    await expectNoAxeViolations();
  });

  const askAgain = "Nothing was done. Cancel this and ask again if you still need it.";
  it.each([
    [
      problem(404, "document.not_found"),
      expiry,
      "This document isn't available anymore.",
      `It may have been deleted. ${askAgain}`,
    ],
    [problem(404, "finding.not_found"), review, "This finding isn't available anymore.", askAgain],
    [
      problem(404, "action_item.not_found"),
      variants[2],
      "This action isn't available anymore.",
      askAgain,
    ],
    [
      { status: 400, body: { code: "validation", errors: { note: ["Planted field error"] } } },
      review,
      "This change can't be saved as proposed.",
      "Nothing was done. Cancel this and ask again.",
    ],
  ])(
    "removes Confirm after %o, which could only fail again, and keeps Cancel",
    async (refusal, variant, head, line) => {
      const fetch = openStored({
        [cards]: { body: [pending(variant)] },
        [confirmRoute]: refusal,
        [cancelRoute]: { body: card({ ...pending(variant), ...cancelled, id: "a-1" }) },
      });
      const shown = await group(variant.title);

      button(variant.confirm).focus();
      await userEvent.keyboard("{Enter}");

      await waitFor(() => expect(notice(head)).toHaveFocus());
      expect(notice(head)?.querySelector("svg.lucide-circle-alert")).not.toBeNull();
      expect(within(shown).getByText(line)).toBeVisible();
      expect(within(shown).queryByText(/You can confirm again/)).toBeNull();
      expect(within(shown).queryByText("Planted field error")).toBeNull();
      expect(within(shown).queryByRole("button", { name: variant.confirm })).toBeNull();
      expect(within(shown).queryByText(sentence)).toBeNull();
      expect(within(shown).queryByText(footer)).toBeNull();
      expect(shown).not.toHaveAccessibleDescription();
      expect(within(shown).getByText(variant.details[0].value)).toBeVisible();
      expect(screen.queryByText("This action is no longer available.")).toBeNull();
      expect(announced()).toEqual([head, line]);
      expect(calls(fetch, "/pending-actions/a-1/confirm")).toHaveLength(1);
      await expectNoAxeViolations();

      await userEvent.tab();
      expect(button("Cancel")).toHaveFocus();
      await userEvent.keyboard("{Enter}");

      await waitFor(() => expect(notice("Cancelled. Nothing was done.")).toHaveFocus());
    },
  );

  it.each([
    [problem(404, "pending_action.not_found")],
    [problem(404, "inspection.not_found")],
    [{ status: 404 }],
  ])("still says the action is no longer available after the 404 %o", async (refusal) => {
    openStored({ [cards]: { body: [pending(expiry)] }, [confirmRoute]: refusal });
    const shown = await group(expiry.title);

    await userEvent.click(button("Save expiry date"));

    expect(await screen.findByText("This action is no longer available.")).toBeVisible();
    expect(within(shown).queryByRole("button")).toBeNull();
    expect(screen.queryByText(/isn't available anymore/)).toBeNull();
  });

  it.each([360, 1280])(
    "shows a 1,000-character reason whole, with its line breaks, at %ipx",
    async (width) => {
      const paragraph =
        "We replaced the blocked hand washing sink on Dec 21 and the supplier's invoice is attached to the maintenance log. ";
      const reason = `${paragraph.repeat(4)}\n\n${paragraph.repeat(4)}\n- photo taken`
        .padEnd(1000, ".")
        .slice(0, 1000);
      // What the details say never picks a label: this rejection still reads "Save review".
      const details = [
        { label: "Finding", value: "Hand washing sink is blocked" },
        { label: "Decision", value: "Reject" },
        { label: "New expiry", value: "Start inspection" },
        { label: "Reason", value: reason },
      ];
      openStored({ [cards]: { body: [card({ ...pending(review), details })] } }, { width });

      const shown = await group(review.title);
      const values = within(shown).getAllByRole("definition");
      expect(values.at(-1)?.textContent).toBe(reason);
      values.forEach((value) =>
        expect(value).toHaveClass("whitespace-pre-wrap", "wrap-break-word", "sm:col-span-2"),
      );
      // Values are prose: tabular figures would widen the hyphen of "Non-compliant".
      values.forEach((value) => expect(value).not.toHaveClass("tabular-nums"));
      expect(shown.innerHTML).not.toMatch(/line-clamp|truncate|overflow-|max-h-/);
      expect(shown.querySelector("[tabindex='0'], details")).toBeNull();
      expect(within(shown).queryByRole("button", { name: /more/i })).toBeNull();
      expect(within(shown).getByRole("button", { name: "Save review" })).toBeVisible();
      await expectNoAxeViolations();
    },
  );
});
