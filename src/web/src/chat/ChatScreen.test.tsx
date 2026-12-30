import { render, screen, waitFor, within } from "@testing-library/react";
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

// The chat has no hub; the Documents page an "Open document" link lands on connects and stays quiet.
vi.mock("@microsoft/signalr", () => import("../test/signalr"));

const storageKey = `normetry.establishment.${me.tenantId}.${me.userId}`;
const never = () => new Promise<Response>(() => {});
const regulation = "Regulation (EC) 852/2004";

const passage =
  "5. Raw materials, ingredients and finished products likely to support the reproduction of pathogenic micro-organisms are not to be kept at temperatures that might result in a risk to health.";
const quote = "not to be kept at temperatures that might result in a risk to health";

const citation = (id: string, sectionPath: string, overrides: object = {}) => ({
  id,
  sourceTitle: "Regulation (EC) No 852/2004 on the hygiene of foodstuffs",
  sourceVersion: "2009-04-20",
  language: "en",
  sectionPath,
  text: passage,
  quote,
  quoteStart: passage.indexOf(quote),
  quoteEnd: passage.indexOf(quote) + quote.length,
  officialUrl: "https://eur-lex.europa.eu/eli/reg/2004/852/oj",
  ...overrides,
});

const claim1 = {
  text: "Keep raw materials out of temperatures that risk health.",
  citations: [citation("cit-1", "Annex II, Chapter IX")],
};
const claim2 = {
  text: "Do not interrupt the cold chain.",
  citations: [citation("cit-2", "Article 4")],
};

const question = "How cold must raw materials be kept?";
const summary = (id: string, establishmentId = "e-lisboa", title: string | null = question) => ({
  id,
  establishmentId,
  title,
  updatedAt: "2026-11-13T09:30:00+00:00",
});
const asked = { id: "m1", role: "user", text: question, createdAt: "" };
const answered = (claims: object[]) => ({
  id: "m2",
  role: "assistant",
  kind: "answer",
  language: "en",
  claims,
  createdAt: "",
});
const saved = { ...summary("c-1"), messages: [asked, answered([claim1, claim2])] };

const createRoute = "POST /ai/establishments/e-lisboa/conversations";
const messagesRoute = (id: string) =>
  `POST /ai/establishments/e-lisboa/conversations/${id}/messages`;
const quota = { limit: 20, remaining: 12, resetsAt: "2026-11-14T00:00:00Z" };

function renderChat(
  routes: Parameters<typeof stubApi>[0] = {},
  { path = "/ask", width = 1280 } = {},
) {
  mockViewport(width);
  localStorage.setItem(storageKey, "e-lisboa");
  window.history.replaceState(null, "", path);
  const fetch = stubApi({
    "/me": { body: me },
    "/establishments": { body: establishments },
    "/ai/conversations": { body: [] },
    "/chat/quota": { body: quota },
    ...routes,
  });
  render(<App auth={createAuth(fakeOidc().oidc)} />);
  return fetch;
}

const composer = () => screen.findByRole("textbox", { name: "Your question" });
const messages = () => screen.getByRole("list", { name: "Messages" });
const conversation = () => screen.getByRole("region", { name: /./ });
const liveRegion = () => document.querySelector("[aria-live='polite'] p")!.parentElement!;

async function ask(text = question) {
  await userEvent.type(await composer(), `${text}{Enter}`);
}

/** A new conversation whose first answer streams from the returned response. */
function newConversation(stream = sseResponse()) {
  return {
    stream,
    routes: {
      [createRoute]: { status: 201, body: summary("c-new", "e-lisboa", null) },
      [messagesRoute("c-new")]: () => Promise.resolve(stream.response),
    },
  };
}

describe("new conversation", () => {
  it("shows the jurisdiction, the language rule and the quota", async () => {
    renderChat();

    expect(await screen.findByRole("heading", { name: `Ask about ${regulation}` })).toBeVisible();
    expect(
      screen.getByText(
        "Ask in English or Portuguese. Sources are quoted in the language you ask in.",
      ),
    ).toBeVisible();
    expect(screen.getByRole("heading", { level: 2, name: "New conversation" })).toBeVisible();
    expect(screen.getByText(`Bistro Lisboa · ${regulation}`)).toBeVisible();
    expect(await screen.findByText("12 of 20 messages left today")).toBeVisible();
    expect(await screen.findByText("No conversations yet")).toBeVisible();
    expect(screen.getByRole("button", { name: "Send" })).toHaveAttribute("aria-disabled", "true");
    await expectNoAxeViolations();
  });

  it("does not send an empty question, and Shift+Enter breaks the line", async () => {
    const fetch = renderChat();
    const field = await composer();

    await userEvent.type(field, "   {Enter}");
    await userEvent.type(field, "{Shift>}{Enter}{/Shift}");

    expect(fetch).not.toHaveBeenCalledWith(
      expect.stringContaining("/conversations"),
      expect.objectContaining({ method: "POST" }),
    );
    expect(field).toHaveValue("   \n");
  });
});

describe("a streamed answer", () => {
  it("creates the conversation on the first send and shows claims in order as they arrive", async () => {
    const { stream, routes } = newConversation(
      sseResponse({
        "RateLimit-Limit": "20",
        "RateLimit-Remaining": "11",
        "RateLimit-Reset": "60",
      }),
    );
    const fetch = renderChat(routes);

    await ask();

    await waitFor(() => expect(window.location.pathname).toBe("/conversations/c-new"));
    expect(within(messages()).getByText(question)).toBeVisible();
    expect(liveRegion()).toHaveTextContent(`Checking ${regulation}…`);
    expect(await composer()).toHaveValue("");
    expect(await composer()).toHaveFocus();
    const row = within(screen.getByRole("navigation", { name: "Conversations" })).getByRole(
      "link",
      { name: /How cold must raw materials be kept\?/ },
    );
    expect(row).toHaveAttribute("aria-current", "page");
    expect(
      fetch.mock.calls.find(([url]) => url.endsWith("/conversations/c-new/messages"))?.[1],
    ).toMatchObject({ method: "POST", body: JSON.stringify({ text: question }) });
    expect(await screen.findByText("11 of 20 messages left today")).toBeVisible();

    stream.send("claim", claim1);
    expect(await within(messages()).findByText(claim1.text)).toBeInTheDocument();
    expect(within(messages()).queryByText(claim2.text)).toBeNull();
    const answer = within(messages()).getAllByRole("listitem")[1];
    expect(answer).toHaveAttribute("aria-busy", "true");
    expect(screen.getByRole("button", { name: "Send" })).toHaveAttribute("aria-disabled", "true");
    expect(screen.getByRole("button", { name: "Delete conversation" })).toHaveAttribute(
      "aria-disabled",
      "true",
    );
    await expectNoAxeViolations();

    stream.send("claim", claim2);
    stream.send("done", {});
    stream.close();

    expect(await within(messages()).findByText(claim2.text)).toBeInTheDocument();
    await waitFor(() => expect(answer).toHaveAttribute("aria-busy", "false"));
    expect(answer.textContent.indexOf(claim1.text)).toBeLessThan(
      answer.textContent.indexOf(claim2.text),
    );
    expect(liveRegion()).toHaveTextContent(claim1.text);
    expect(liveRegion()).toHaveTextContent("Answer complete.");
    expect(
      await within(answer).findByRole("button", { name: "View source · Article 4" }),
    ).toHaveAttribute("aria-expanded", "false");
    expect(
      within(answer).getByRole("button", { name: "View source · Annex II, Chapter IX" }),
    ).toBeVisible();
    await expectNoAxeViolations();
  });

  it("marks a Portuguese answer in the English interface as Portuguese", async () => {
    const { stream, routes } = newConversation();
    renderChat(routes);
    await ask("Qual a temperatura para matérias-primas?");
    const claim = {
      text: "Mantenha as matérias-primas fora de temperaturas de risco.",
      citations: [citation("cit-pt", "Anexo II, Capítulo IX", { language: "pt" })],
      language: "pt",
    };

    stream.send("claim", claim);
    stream.send("done", {});

    await within(messages()).findByRole("button", { name: "View source · Anexo II, Capítulo IX" });
    expect(within(messages()).getByText(claim.text)).toHaveAttribute("lang", "pt");
    expect(within(liveRegion()).getByText(claim.text)).toHaveAttribute("lang", "pt");
    expect(await within(liveRegion()).findByText("Answer complete.")).not.toHaveAttribute("lang");
  });

  it("renders a refusal as one message", async () => {
    const { stream, routes } = newConversation();
    renderChat(routes);
    await ask();

    stream.send("refusal", { reason: "low_score" });

    const refusal = await within(messages()).findByText(
      `There isn't enough basis in ${regulation} to answer this question.`,
    );
    expect(refusal).toBeVisible();
    expect(
      within(messages()).getByText("Try rephrasing it or asking about a specific requirement."),
    ).toBeVisible();
    expect(within(messages()).queryByRole("button")).toBeNull();
    await expectNoAxeViolations();
  });

  it("never shows a claim without a citation, nor unknown events", async () => {
    const { stream, routes } = newConversation();
    renderChat(routes);
    await ask();

    stream.send("claim", { text: "An unchecked statement.", citations: [] });
    stream.send("note", { text: "Free text from the model." });
    stream.send("done", {});

    expect(
      await within(messages()).findByText(
        `There isn't enough basis in ${regulation} to answer this question.`,
      ),
    ).toBeVisible();
    expect(screen.queryByText("An unchecked statement.")).toBeNull();
    expect(screen.queryByText("Free text from the model.")).toBeNull();
  });

  it("shows unavailable with Try again, which retries in place", async () => {
    const first = sseResponse();
    const second = sseResponse();
    renderChat({
      [createRoute]: { status: 201, body: summary("c-new", "e-lisboa", null) },
      [messagesRoute("c-new")]: [
        () => Promise.resolve(first.response),
        () => Promise.resolve(second.response),
      ],
    });
    await ask();

    first.send("unavailable", {});

    const alert = await within(messages()).findByRole("alert");
    expect(alert).toHaveTextContent("The assistant is unavailable right now.");
    expect(alert).toHaveTextContent("Try again in a few minutes.");
    expect(alert).toHaveTextContent("Trying again uses one of today's messages.");
    await expectNoAxeViolations();

    await userEvent.click(within(alert).getByRole("button", { name: "Try again" }));
    expect(await composer()).toHaveFocus();
    second.send("claim", claim1);
    second.send("done", {});

    expect(await within(messages()).findByText(claim1.text)).toBeInTheDocument();
    expect(within(messages()).queryByRole("alert")).toBeNull();
    expect(within(messages()).getAllByText(question)).toHaveLength(1);
  });

  it("shows a gateway 5xx as unavailable", async () => {
    renderChat({
      [createRoute]: { status: 201, body: summary("c-new", "e-lisboa", null) },
      [messagesRoute("c-new")]: { status: 502 },
    });
    await ask();

    expect(await within(messages()).findByRole("alert")).toHaveTextContent(
      "The assistant is unavailable right now.",
    );
  });

  it("shows a network error before any claim", async () => {
    renderChat({
      [createRoute]: { status: 201, body: summary("c-new", "e-lisboa", null) },
      [messagesRoute("c-new")]: () => Promise.reject(new TypeError("Failed to fetch")),
    });
    await ask();

    const alert = await within(messages()).findByRole("alert");
    expect(alert).toHaveTextContent(
      "Couldn't reach Normetry. Check your connection and try again.",
    );
    expect(within(alert).getByRole("button", { name: "Try again" })).toBeVisible();
    await expectNoAxeViolations();
  });

  it("keeps the claims when the connection drops mid-answer", async () => {
    const { stream, routes } = newConversation();
    renderChat(routes);
    await ask();

    stream.send("claim", claim1);
    stream.close();

    expect(await within(messages()).findByRole("alert")).toHaveTextContent(
      "The connection dropped before the answer finished.",
    );
    expect(within(messages()).getByText(claim1.text)).toBeInTheDocument();
  });

  it("shows a generic message for another 4xx", async () => {
    renderChat({ [createRoute]: { status: 400 } });
    await ask();

    expect(await within(messages()).findByRole("alert")).toHaveTextContent(
      "Couldn't get an answer. Try again.",
    );
  });

  it("goes home and focuses its heading when a 403 takes the chat away", async () => {
    renderChat({
      "/me": [
        { body: me },
        { body: { ...me, permissions: ["establishments.read", "documents.read"] } },
      ],
      [createRoute]: { status: 403, body: { code: "permission.denied" } },
    });
    await ask();

    await waitFor(() => expect(window.location.pathname).toBe("/overview"));
    await waitFor(() =>
      expect(screen.getByRole("heading", { level: 2, name: "Bistro Lisboa" })).toHaveFocus(),
    );
  });

  it("goes home to Profiles and focuses its heading when a 403 takes the chat away", async () => {
    renderChat({
      "/me": [{ body: me }, { body: { ...me, permissions: ["profiles.read"] } }],
      [createRoute]: { status: 403, body: { code: "permission.denied" } },
    });
    await ask();

    await waitFor(() => expect(window.location.pathname).toBe("/settings/profiles"));
    await waitFor(() =>
      expect(screen.getByRole("heading", { level: 2, name: "Profiles" })).toHaveFocus(),
    );
  });

  it("on 429 takes the question back to the composer and shows the quota notice", async () => {
    renderChat({
      [createRoute]: { status: 201, body: summary("c-new", "e-lisboa", null) },
      [messagesRoute("c-new")]: { status: 429, headers: { "Retry-After": "21600" } },
    });
    await ask();

    expect(
      await within(conversation()).findByText("You've used all of today's messages"),
    ).toBeVisible();
    expect(
      within(conversation()).getByText(
        "Your plan includes 20 messages a day. You can ask again in 6 hours.",
      ),
    ).toBeVisible();
    expect(await composer()).toHaveValue(question);
    expect(screen.queryByRole("list", { name: "Messages" })).toBeNull();
    expect(screen.getByText("0 of 20 messages left today")).toBeVisible();
    const send = screen.getByRole("button", { name: "Send" });
    expect(send).toHaveAttribute("aria-disabled", "true");
    expect(send).toHaveAccessibleDescription(/You've used all of today's messages/);
    expect(liveRegion()).toHaveTextContent("You've used all of today's messages");
    await expectNoAxeViolations();
  });

  it("on a rate_limited 429 says when to try again, apart from the daily quota", async () => {
    renderChat({
      [createRoute]: { status: 201, body: summary("c-new", "e-lisboa", null) },
      [messagesRoute("c-new")]: {
        status: 429,
        headers: { "Retry-After": "3" },
        body: { status: 429, code: "rate_limited" },
      },
    });
    await ask();

    const notice = await within(conversation()).findByText("Too many requests right now.");
    expect(notice).toBeVisible();
    expect(within(conversation()).getByText("Try again in 3 seconds.")).toBeVisible();
    expect(screen.queryByText("You've used all of today's messages")).toBeNull();
    expect(screen.getByText("12 of 20 messages left today")).toBeVisible();
    expect(await composer()).toHaveValue(question);
    const send = screen.getByRole("button", { name: "Send" });
    expect(send).toHaveAttribute("aria-disabled", "true");
    expect(send).toHaveAccessibleDescription(/Too many requests right now/);
    expect(liveRegion()).toHaveTextContent("Too many requests right now.");
    expect(liveRegion()).toHaveTextContent("Try again in 3 seconds.");
    await expectNoAxeViolations();
  });

  it("releases Send when the rate limit's Retry-After has passed, also on the create call", async () => {
    renderChat({
      [createRoute]: {
        status: 429,
        headers: { "Retry-After": "0" },
        body: { status: 429, code: "rate_limited" },
      },
    });
    await ask();

    expect(await composer()).toHaveValue(question);
    await waitFor(() =>
      expect(screen.getByRole("button", { name: "Send" })).toHaveAttribute(
        "aria-disabled",
        "false",
      ),
    );
    expect(within(conversation()).queryByText("Too many requests right now.")).toBeNull();
    expect(screen.queryByRole("list", { name: "Messages" })).toBeNull();
  });

  it("aborts the answer and starts over when the establishment changes", async () => {
    const { routes } = newConversation();
    const fetch = renderChat(routes);
    await ask();
    await waitFor(() => expect(window.location.pathname).toBe("/conversations/c-new"));
    const user = userEvent.setup();

    const switcher = screen.getByRole("combobox", { name: "Establishment" });
    switcher.focus();
    await user.keyboard("{Enter}");
    await screen.findByRole("listbox");
    await user.keyboard("{ArrowDown}{Enter}");

    await waitFor(() => expect(window.location.pathname).toBe("/ask"));
    const call = fetch.mock.calls.find(([url]) => url.endsWith("/messages"));
    expect(call?.[1]?.signal?.aborted).toBe(true);
    expect(screen.getByText("Bistro São Paulo · Anvisa RDC 216/2004")).toBeVisible();
    expect(screen.getByRole("heading", { level: 2, name: "New conversation" })).toBeVisible();
  });
});

describe("a saved conversation", () => {
  it("shows skeleton turns while it loads", async () => {
    renderChat(
      { "/ai/conversations": { body: [summary("c-1")] }, "/ai/conversations/c-1": never },
      {
        path: "/conversations/c-1",
      },
    );

    const region = await screen.findByRole("region", { name: question });
    expect(region).toHaveAttribute("aria-busy", "true");
    expect(within(region).getByText("Loading conversation…")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Send" })).toHaveAttribute("aria-disabled", "true");
    await expectNoAxeViolations();
  });

  it("says it is loading once when the title is not known yet", async () => {
    renderChat({ "/ai/conversations/c-1": never }, { path: "/conversations/c-1" });

    const heading = await screen.findByRole("heading", { level: 2, name: "Loading conversation…" });
    expect(screen.getAllByText("Loading conversation…")).toEqual([heading.lastElementChild]);
    await expectNoAxeViolations();
  });

  it("shows stored answers whole, with their chips", async () => {
    renderChat(
      { "/ai/conversations": { body: [summary("c-1")] }, "/ai/conversations/c-1": { body: saved } },
      { path: "/conversations/c-1" },
    );

    expect(
      await within(await screen.findByRole("list", { name: "Messages" })).findByText(claim2.text),
    ).toBeVisible();
    expect(
      screen.getByRole("button", { name: "View source · Annex II, Chapter IX" }),
    ).toBeVisible();
    expect(conversation()).toHaveAttribute("aria-busy", "false");
    expect(within(messages()).getByText(claim1.text)).toHaveAttribute("lang", "en");
    expect(
      within(screen.getByRole("navigation", { name: "Conversations" })).getByRole("link", {
        name: /How cold/,
      }),
    ).toHaveAttribute("aria-current", "page");
    await expectNoAxeViolations();
  });

  it("shows a load error with Try again", async () => {
    renderChat(
      { "/ai/conversations/c-1": [{ status: 503 }, { status: 503 }, { body: saved }] },
      { path: "/conversations/c-1" },
    );

    const alert = await screen.findByRole("alert", {}, { timeout: 3000 });
    expect(alert).toHaveTextContent("Couldn't load this conversation");
    await expectNoAxeViolations();
    await userEvent.click(within(alert).getByRole("button", { name: "Try again" }));

    expect(await screen.findByRole("list", { name: "Messages" })).toBeVisible();
    await waitFor(() =>
      expect(screen.getByRole("heading", { level: 2, name: question })).toHaveFocus(),
    );
  });

  it("moves focus to the heading when Try again finds the conversation gone", async () => {
    renderChat(
      { "/ai/conversations/c-1": [{ status: 503 }, { status: 503 }, { status: 404 }] },
      { path: "/conversations/c-1" },
    );

    const alert = await screen.findByRole("alert", {}, { timeout: 3000 });
    await userEvent.click(within(alert).getByRole("button", { name: "Try again" }));

    expect(await screen.findByText("This conversation isn't available")).toBeVisible();
    await waitFor(() =>
      expect(screen.getByRole("heading", { level: 2, name: "New conversation" })).toHaveFocus(),
    );
  });

  it("shows not found, and starts a new conversation from there", async () => {
    renderChat({ "/ai/conversations/c-gone": { status: 404 } }, { path: "/conversations/c-gone" });

    expect(await screen.findByText("This conversation isn't available")).toBeVisible();
    expect(screen.getByText("It may have been deleted.")).toBeVisible();
    await expectNoAxeViolations();
    await userEvent.click(screen.getByRole("button", { name: "Start a new conversation" }));

    expect(window.location.pathname).toBe("/ask");
    expect(await composer()).toHaveFocus();
  });

  it("says so when the conversation is gone on send, and focuses the way out", async () => {
    renderChat(
      {
        "/ai/conversations": { body: [summary("c-1")] },
        "/ai/conversations/c-1": { body: saved },
        [messagesRoute("c-1")]: { status: 404 },
      },
      { path: "/conversations/c-1" },
    );
    await screen.findByRole("list", { name: "Messages" });

    await ask("And frozen food?");

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("This conversation isn't available");
    await waitFor(() =>
      expect(within(alert).getByRole("button", { name: "Start a new conversation" })).toHaveFocus(),
    );
    await expectNoAxeViolations();
  });

  it.each([
    ["from the list", { body: [summary("c-sp", "e-sao-paulo")] }],
    ["from the conversation when the list fails", { status: 404 }],
  ])("selects the establishment of a conversation opened by URL, %s", async (_case, list) => {
    renderChat(
      {
        "/ai/conversations": list,
        "/ai/conversations/c-sp": { body: { ...saved, ...summary("c-sp", "e-sao-paulo") } },
      },
      { path: "/conversations/c-sp" },
    );

    expect(await screen.findByText("Bistro São Paulo · Anvisa RDC 216/2004")).toBeVisible();
    expect(
      await within(await screen.findByRole("list", { name: "Messages" })).findByText(claim1.text),
    ).toBeVisible();
  });

  it("deletes after confirmation and goes to a new conversation", async () => {
    renderChat(
      {
        "/ai/conversations": [{ body: [summary("c-1")] }, { body: [] }],
        "/ai/conversations/c-1": { body: saved },
        "DELETE /ai/conversations/c-1": { status: 204 },
      },
      { path: "/conversations/c-1" },
    );
    await screen.findByRole("list", { name: "Messages" });

    await userEvent.click(screen.getByRole("button", { name: "Delete conversation" }));

    const dialog = await screen.findByRole("alertdialog", { name: "Delete this conversation?" });
    expect(dialog).toHaveAccessibleDescription(
      `“${question}” and its answers will be deleted. This can't be undone.`,
    );
    expect(within(dialog).getByRole("button", { name: "Cancel" })).toHaveFocus();
    await expectNoAxeViolations();
    await userEvent.click(within(dialog).getByRole("button", { name: "Delete" }));

    await waitFor(() => expect(screen.queryByRole("alertdialog")).toBeNull());
    expect(window.location.pathname).toBe("/ask");
    await waitFor(() =>
      expect(screen.getByRole("heading", { level: 2, name: "New conversation" })).toHaveFocus(),
    );
    expect(liveRegion()).toHaveTextContent("Conversation deleted.");
    expect(screen.queryByRole("link", { name: /How cold/ })).toBeNull();
  });

  it("keeps the dialog open when the delete fails", async () => {
    renderChat(
      {
        "/ai/conversations": { body: [summary("c-1")] },
        "/ai/conversations/c-1": { body: saved },
        "DELETE /ai/conversations/c-1": { status: 503 },
      },
      { path: "/conversations/c-1" },
    );
    await screen.findByRole("list", { name: "Messages" });
    await userEvent.click(screen.getByRole("button", { name: "Delete conversation" }));
    const dialog = await screen.findByRole("alertdialog");

    await userEvent.click(within(dialog).getByRole("button", { name: "Delete" }));

    expect(await within(dialog).findByRole("alert")).toHaveTextContent(
      "Couldn't delete the conversation. Try again.",
    );
    expect(window.location.pathname).toBe("/conversations/c-1");
    await expectNoAxeViolations();
  });

  it("keeps a 403 in the dialog until it closes, then refetches /me and focuses the refusal", async () => {
    const fetch = renderChat(
      {
        "/me": [
          { body: me },
          { body: { ...me, permissions: ["establishments.read", "documents.read"] } },
        ],
        "/ai/conversations": { body: [summary("c-1")] },
        "/ai/conversations/c-1": { body: saved },
        "DELETE /ai/conversations/c-1": { status: 403, body: { code: "permission.denied" } },
      },
      { path: "/conversations/c-1" },
    );
    const meCalls = () => fetch.mock.calls.filter(([input]) => input === "/api/me").length;
    await screen.findByRole("list", { name: "Messages" });
    await userEvent.click(screen.getByRole("button", { name: "Delete conversation" }));
    const dialog = await screen.findByRole("alertdialog");

    await userEvent.click(within(dialog).getByRole("button", { name: "Delete" }));

    expect(await within(dialog).findByRole("alert")).toHaveTextContent(
      "You no longer have permission to do this.",
    );
    expect(meCalls()).toBe(1);
    await userEvent.keyboard("{Escape}");

    const refusal = await screen.findByRole("heading", {
      name: "You don't have access to Ask the Regulation",
    });
    expect(refusal).toBeVisible();
    await waitFor(() => expect(refusal).toHaveFocus());
    expect(meCalls()).toBe(2);
  });
});

describe("source panel", () => {
  const openSaved = (width: number, conversationOverride = saved) =>
    renderChat(
      {
        "/ai/conversations": { body: [summary("c-1")] },
        "/ai/conversations/c-1": { body: conversationOverride },
      },
      { path: "/conversations/c-1", width },
    );

  it("opens inline from 1280px with the quote highlighted, and closes with Esc", async () => {
    openSaved(1280);
    const chip = await screen.findByRole("button", { name: "View source · Annex II, Chapter IX" });

    await userEvent.click(chip);

    const panel = screen.getByRole("complementary", { name: "Source" });
    expect(chip).toHaveAttribute("aria-expanded", "true");
    expect(chip).toHaveAttribute("aria-controls", panel.id);
    expect(within(panel).getByRole("heading", { name: "Source" })).toHaveFocus();
    expect(panel.querySelector("mark")).toHaveTextContent(quote);
    expect(panel).toHaveTextContent("Quoted passage:");
    expect(within(panel).getByText("Version 2009-04-20 · English")).toBeVisible();
    expect(within(panel).getByText(passage.slice(0, 20), { exact: false })).toHaveAttribute(
      "lang",
      "en",
    );
    const link = within(panel).getByRole("link", { name: /Open the official page/ });
    expect(link).toHaveAttribute("href", "https://eur-lex.europa.eu/eli/reg/2004/852/oj");
    expect(link).toHaveAttribute("target", "_blank");
    expect(link).toHaveAttribute("rel", "noopener noreferrer");
    await expectNoAxeViolations();

    await userEvent.keyboard("{Escape}");

    expect(screen.queryByRole("complementary", { name: "Source" })).toBeNull();
    expect(chip).toHaveFocus();
    expect(chip).toHaveAttribute("aria-expanded", "false");
  });

  it("opens in a sheet below 1280px and gives focus back to the chip", async () => {
    openSaved(1024);
    const chip = await screen.findByRole("button", { name: "View source · Article 4" });

    await userEvent.click(chip);

    const sheet = await screen.findByRole("dialog", { name: "Source" });
    await waitFor(() =>
      expect(within(sheet).getByRole("heading", { name: "Source" })).toHaveFocus(),
    );
    expect(sheet.querySelector("mark")).toHaveTextContent(quote);
    await expectNoAxeViolations();
    await userEvent.click(within(sheet).getByRole("button", { name: "Close source" }));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await waitFor(() => expect(chip).toHaveFocus());
  });

  it("shows the quote apart when it cannot be located in the passage", async () => {
    const unmapped = {
      ...claim1,
      citations: [citation("cit-1", "Annex II, Chapter IX", { quoteStart: null, quoteEnd: null })],
    };
    openSaved(1280, {
      ...saved,
      messages: [asked, answered([unmapped])],
    });

    await userEvent.click(
      await screen.findByRole("button", { name: "View source · Annex II, Chapter IX" }),
    );

    const panel = screen.getByRole("complementary", { name: "Source" });
    expect(panel.querySelector("mark")).toBeNull();
    expect(within(panel).getByText("Quoted passage")).toBeVisible();
    expect(within(panel).getByText(quote)).toBeVisible();
  });

  describe("of the establishment's document", () => {
    const sop = "Walk-in cooler: the display must read 4°C (39°F) or less at every check.";
    const sopQuote = "must read 4°C (39°F) or less";
    const documentCitation = (overrides: object = {}) => ({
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
      text: sop,
      quote: sopQuote,
      quoteStart: sop.indexOf(sopQuote),
      quoteEnd: sop.indexOf(sopQuote) + sopQuote.length,
      ...overrides,
    });
    const both = (document: object) => ({
      ...saved,
      messages: [
        asked,
        answered([
          {
            text: "Our walk-in log requires 4 °C, within the rule's limit.",
            citations: [
              { ...citation("cit-1", "Annex II, Chapter IX"), sourceType: "regulation" },
              document,
            ],
          },
        ]),
      ],
    });

    it("has its own chip and panel, with the quote highlighted and a link to the document", async () => {
      openSaved(1280, both(documentCitation()));

      const regulationChip = await screen.findByRole("button", {
        name: "View source · Annex II, Chapter IX",
      });
      const chip = screen.getByRole("button", {
        name: "Cold holding SOP · Page 1 (this establishment's document), view source",
      });
      // The title truncates first; the section keeps up to half the chip.
      expect(within(chip).getByText("Cold holding SOP")).toHaveClass("min-w-0", "truncate");
      expect(within(chip).getByText("· Page 1")).toHaveClass("shrink-0", "max-w-1/2");
      expect(chip.querySelectorAll("svg")).toHaveLength(2);
      expect(regulationChip.querySelectorAll("svg")).toHaveLength(1);
      await expectNoAxeViolations();

      await userEvent.click(chip);

      const panel = screen.getByRole("complementary", { name: "Source" });
      expect(chip).toHaveAttribute("aria-expanded", "true");
      expect(within(panel).getByRole("heading", { name: "Source" })).toHaveFocus();
      expect(within(panel).getByText("Establishment document · SOP")).toBeVisible();
      expect(within(panel).getByText("Cold holding SOP")).toBeVisible();
      expect(within(panel).getByText("Page 1 · Version 3 · English")).toBeVisible();
      expect(panel.querySelector("mark")).toHaveTextContent(sopQuote);
      expect(within(panel).getByText(sop.slice(0, 20), { exact: false })).toHaveAttribute(
        "lang",
        "en",
      );
      const link = within(panel).getByRole("link", { name: "Open document" });
      expect(link).toHaveAttribute("href", "/documents/d-1");
      expect(link).not.toHaveAttribute("target");
      expect(within(panel).queryByRole("link", { name: /official page/ })).toBeNull();
      expect(
        within(panel).getByText(
          "This is the copy stored with the answer. The document may have changed since.",
        ),
      ).toBeVisible();
      await expectNoAxeViolations();
    });

    it("says Document when untitled, and has no link without documents.read", async () => {
      renderChat(
        {
          "/me": { body: { ...me, permissions: ["establishments.read", "chat.ask"] } },
          "/ai/conversations": { body: [summary("c-1")] },
          "/ai/conversations/c-1": {
            body: both(documentCitation({ documentTitle: null, documentType: null })),
          },
        },
        { path: "/conversations/c-1", width: 1024 },
      );

      const chip = await screen.findByRole("button", {
        name: "Document · Page 1 (this establishment's document), view source",
      });
      await userEvent.click(chip);

      const sheet = await screen.findByRole("dialog", { name: "Source" });
      expect(within(sheet).getByText("Establishment document")).toBeVisible();
      expect(within(sheet).getByText("Untitled document")).toBeVisible();
      expect(sheet.querySelector("mark")).toHaveTextContent(sopQuote);
      expect(within(sheet).queryByRole("link")).toBeNull();
      await expectNoAxeViolations();
    });

    it("shows the title alone, and no section in the meta, when the passage has no section", async () => {
      openSaved(1280, both(documentCitation({ sectionPath: "" })));

      const chip = await screen.findByRole("button", {
        name: "Cold holding SOP (this establishment's document), view source",
      });
      expect(chip).toHaveTextContent(/^Cold holding SOP$/);
      await userEvent.click(chip);

      const panel = screen.getByRole("complementary", { name: "Source" });
      expect(within(panel).getByText("Version 3 · English")).toBeVisible();
    });

    it("opens the document's page from the sheet, its heading focused", async () => {
      renderChat(
        {
          "/ai/conversations": { body: [summary("c-1")] },
          "/ai/conversations/c-1": { body: both(documentCitation()) },
          "/establishments/e-lisboa/documents": { body: [] },
          "/documents/d-1": {
            body: {
              id: "d-1",
              establishmentId: "e-lisboa",
              title: "Cold holding SOP",
              type: "Sop",
              createdAt: "2026-11-13T09:30:00+00:00",
              updatedAt: "2026-11-13T09:30:00+00:00",
              currentVersionNumber: 3,
              expiresOn: null,
              versions: [],
            },
          },
        },
        { path: "/conversations/c-1", width: 1024 },
      );
      await userEvent.click(
        await screen.findByRole("button", { name: /^Cold holding SOP · Page 1 / }),
      );
      const sheet = await screen.findByRole("dialog", { name: "Source" });

      await userEvent.click(within(sheet).getByRole("link", { name: "Open document" }));

      await waitFor(() => expect(window.location.pathname).toBe("/documents/d-1"));
      expect(screen.queryByRole("dialog")).toBeNull();
      await waitFor(() =>
        expect(screen.getByRole("heading", { level: 2, name: "Cold holding SOP" })).toHaveFocus(),
      );
    });
  });
});

describe("conversation list", () => {
  it("shows skeleton rows while loading", async () => {
    renderChat({ "/ai/conversations": never });

    const list = await screen.findByRole("navigation", { name: "Conversations" });
    expect(list).toHaveAttribute("aria-busy", "true");
    expect(within(list).getByText("Loading conversations…")).toBeInTheDocument();
    await expectNoAxeViolations();
  });

  it("shows the selected establishment's conversations, latest first", async () => {
    renderChat({
      "/ai/conversations": {
        body: [
          { ...summary("c-old"), title: "Older question", updatedAt: "2025-03-02T10:00:00Z" },
          summary("c-sp", "e-sao-paulo", "Pergunta em São Paulo"),
          { ...summary("c-new"), title: null, updatedAt: "2026-11-10T10:00:00Z" },
        ],
      },
    });

    const list = await screen.findByRole("navigation", { name: "Conversations" });
    const rows = await within(list).findAllByRole("link");
    expect(rows.map((row) => row.textContent)).toEqual([
      "Untitled conversationNov 10",
      "Older questionMar 2, 2025",
    ]);
    expect(within(list).queryByText("Pergunta em São Paulo")).toBeNull();
    await expectNoAxeViolations();
  });

  it("shows an error with Try again", async () => {
    renderChat({
      "/ai/conversations": [{ status: 503 }, { status: 503 }, { body: [summary("c-1")] }],
    });

    const alert = await screen.findByRole("alert", {}, { timeout: 3000 });
    expect(alert).toHaveTextContent("Couldn't load conversations");
    await expectNoAxeViolations();
    await userEvent.click(within(alert).getByRole("button", { name: "Try again" }));

    expect(await screen.findByRole("link", { name: /How cold/ })).toBeVisible();
    expect(screen.getByRole("heading", { level: 2, name: "Conversations" })).toHaveFocus();
  });

  it("in its sheet, Try again focuses the heading that names the sheet", async () => {
    renderChat(
      { "/ai/conversations": [{ status: 503 }, { status: 503 }, { body: [summary("c-1")] }] },
      { width: 600 },
    );
    await userEvent.click(await screen.findByRole("button", { name: "Show conversations" }));

    const sheet = await screen.findByRole("dialog", { name: "Conversations" });
    const alert = await within(sheet).findByRole("alert", {}, { timeout: 3000 });
    await expectNoAxeViolations();
    await userEvent.click(within(alert).getByRole("button", { name: "Try again" }));

    expect(await within(sheet).findByRole("link", { name: /How cold/ })).toBeVisible();
    await waitFor(() =>
      expect(within(sheet).getByRole("heading", { level: 2, name: "Conversations" })).toHaveFocus(),
    );
    expect(screen.getByRole("dialog", { name: "Conversations" })).toBe(sheet);
  });

  it("is a sheet below 768px; a row opens and focuses the conversation", async () => {
    renderChat(
      {
        "/ai/conversations": { body: [summary("c-1")] },
        "/ai/conversations/c-1": { body: saved },
      },
      { width: 600 },
    );
    expect(screen.queryByRole("navigation", { name: "Conversations" })).toBeNull();

    await userEvent.click(await screen.findByRole("button", { name: "Show conversations" }));

    let sheet = await screen.findByRole("dialog", { name: "Conversations" });
    await expectNoAxeViolations();
    await userEvent.click(within(sheet).getByRole("button", { name: "Close conversations" }));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await waitFor(() =>
      expect(screen.getByRole("button", { name: "Show conversations" })).toHaveFocus(),
    );
    await userEvent.click(screen.getByRole("button", { name: "Show conversations" }));
    sheet = await screen.findByRole("dialog", { name: "Conversations" });
    await userEvent.click(await within(sheet).findByRole("link", { name: /How cold/ }));

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(window.location.pathname).toBe("/conversations/c-1");
    await waitFor(() =>
      expect(screen.getByRole("heading", { level: 2, name: question })).toHaveFocus(),
    );
  });
});

describe("the organization's records", () => {
  const listed = [
    { id: "e-1", name: "Cantina Aurora", type: "Restaurant", jurisdiction: "BR" },
    { id: "e-2", name: "Harbor Grill", type: "Restaurant", jurisdiction: "US" },
    { id: "e-3", name: "Bistro Lumière", type: "Pharmacy", jurisdiction: "EU" },
    { id: "e-4", name: "Padaria Sol", type: "Bakery", jurisdiction: "PT" },
  ];
  const tool = { tool: "list_establishments", title: "List establishments" };
  const records = (result: unknown, overrides: object = {}) => ({
    id: "p-1",
    ...tool,
    result,
    ...overrides,
  });
  const findings = { tool: "latest_findings", title: "Latest findings" };
  const refusalLine = `There isn't enough basis in ${regulation} to answer this question.`;
  const snapshot = "Read Dec 29, 2026, 3:42 PM. These records may have changed since.";

  const block = (title = tool.title) =>
    screen.findByRole("group", { name: `Your organization's records ${title}` });
  const answer = () => within(messages()).getAllByRole("listitem")[1];
  const announced = () =>
    [...document.querySelectorAll("[aria-live='polite'] p")].map((line) => line.textContent);

  /** A saved conversation whose answer has these stored parts, created at 3:42 PM local time. */
  function openStored(parts: unknown[], { kind = "answer", width = 1280 } = {}) {
    const message = { ...answered([]), kind, parts, createdAt: "2026-12-29T15:42:00" };
    return renderChat(
      {
        "/ai/conversations": { body: [summary("c-1")] },
        "/ai/conversations/c-1": { body: { ...summary("c-1"), messages: [asked, message] } },
      },
      { path: "/conversations/c-1", width },
    );
  }

  /** Lays every scroller out with this content height (jsdom measures nothing: 0 fits). */
  function layOut(scrollHeight: number) {
    vi.spyOn(Element.prototype, "scrollHeight", "get").mockReturnValue(scrollHeight);
    vi.stubGlobal(
      "ResizeObserver",
      class {
        private readonly onResize: () => void;
        constructor(onResize: () => void) {
          this.onResize = onResize;
        }
        observe() {
          this.onResize();
        }
        unobserve() {}
        disconnect() {}
      },
    );
  }

  describe("in a live answer", () => {
    it("shows the establishments before the claims, says them and adds no tab stop", async () => {
      layOut(0);
      const { stream, routes } = newConversation();
      renderChat(routes);
      await ask();
      expect(within(messages()).getByText(`Checking ${regulation}…`)).toBeVisible();

      stream.send("data", records(listed));

      const group = await block();
      expect(within(messages()).queryByText(`Checking ${regulation}…`)).toBeNull();
      expect(answer()).toHaveAttribute("aria-busy", "true");
      expect(group).toHaveClass("bg-inset", "motion-safe:animate-fade-in");
      expect(group).toHaveAccessibleDescription(
        /^Read .+, \d{4}, .+\. These records may have changed since\.$/,
      );
      expect(group.querySelector("svg.lucide-database")).toHaveAttribute("aria-hidden", "true");
      expect(within(group).getByText("4 establishments")).toBeVisible();
      const table = within(group).getByRole("table", { name: "List establishments" });
      expect(
        within(table)
          .getAllByRole("columnheader")
          .map((th) => th.textContent),
      ).toEqual(["Establishment", "Type", "Jurisdiction"]);
      expect(
        within(table)
          .getAllByRole("row")
          .slice(1)
          .map((row) =>
            within(row)
              .getAllByRole("cell")
              .map((cell) => cell.textContent),
          ),
      ).toEqual([
        ["Restaurant", "Brazil"],
        ["Restaurant", "United States"],
        ["Pharmacy", "European Union"],
        ["Bakery", "PT"],
      ]);
      expect(within(table).getAllByRole("rowheader")[0]).toHaveTextContent(/^Cantina Aurora/);
      expect(group).not.toHaveTextContent("e-1");
      expect(group.querySelector("[tabindex], a, button")).toBeNull();
      await expectNoAxeViolations();

      stream.send("claim", claim1);
      stream.send("done", {});

      expect(
        await within(messages()).findByRole("button", {
          name: "View source · Annex II, Chapter IX",
        }),
      ).toBeVisible();
      expect(answer().textContent.indexOf("List establishments")).toBeLessThan(
        answer().textContent.indexOf(claim1.text),
      );
      await waitFor(() => expect(announced()).toContain("Answer complete."));
      expect(announced()).toEqual([
        `Checking ${regulation}…`,
        "Your organization's records: List establishments.",
        "4 establishments",
        claim1.text,
        "Answer complete.",
      ]);
      expect(await composer()).toHaveFocus();
      await expectNoAxeViolations();
    });

    it("holds a block behind a claim that is still revealing", async () => {
      const { stream, routes } = newConversation();
      renderChat(routes);
      await ask();

      stream.send("claim", claim1);
      stream.send("data", records(listed));

      expect(await within(messages()).findByText(claim1.text)).toBeInTheDocument();
      expect(screen.queryByRole("group", { name: /List establishments/ })).toBeNull();
      const group = await block();
      expect(answer().textContent.indexOf(claim1.text)).toBeLessThan(
        answer().textContent.indexOf("List establishments"),
      );
      expect(group.parentElement).toHaveClass("mt-4");
    });

    it("takes records alone as a complete answer", async () => {
      const { stream, routes } = newConversation();
      renderChat(routes);
      await ask();

      stream.send("data", records(listed.slice(0, 1)));
      stream.send("done", {});

      expect(within(await block()).getByText("1 establishment")).toBeVisible();
      await waitFor(() => expect(answer()).toHaveAttribute("aria-busy", "false"));
      expect(within(messages()).queryByText(refusalLine)).toBeNull();
      expect(announced()).toEqual([
        `Checking ${regulation}…`,
        "Your organization's records: List establishments.",
        "1 establishment",
        "Answer complete.",
      ]);
    });

    it("takes a notice alone as a complete answer, said once and with nothing to press", async () => {
      const { stream, routes } = newConversation();
      renderChat(routes);
      await ask();

      stream.send("not_allowed", findings);
      stream.send("done", {});

      const title = await within(messages()).findByText(
        "Your profile doesn't allow “Latest findings”.",
      );
      expect(title).toBeVisible();
      expect(
        within(messages()).getByText("An administrator can change that in Settings › Profiles."),
      ).toBeVisible();
      await waitFor(() => expect(answer()).toHaveAttribute("aria-busy", "false"));
      expect(answer().querySelector("svg.lucide-lock")).toHaveAttribute("aria-hidden", "true");
      expect(answer().querySelector("a, button, [tabindex], [role='status'], [role='alert']")).toBe(
        null,
      );
      expect(within(messages()).queryByText(refusalLine)).toBeNull();
      expect(announced()).toEqual([
        `Checking ${regulation}…`,
        "Your profile doesn't allow “Latest findings”.",
        "An administrator can change that in Settings › Profiles.",
        "Answer complete.",
      ]);
      await expectNoAxeViolations();
    });

    it("shows both notices above the claims, 16px apart", async () => {
      const { stream, routes } = newConversation();
      renderChat(routes, { width: 1280 });
      mockViewport(1280, { reducedMotion: true });
      await ask();

      stream.send("unavailable_data", tool);
      stream.send("not_allowed", findings);
      stream.send("claim", claim1);
      stream.send("claim", claim2);
      stream.send("done", {});

      const unavailable = await within(messages()).findByText(
        "“List establishments” isn't available right now.",
      );
      expect(
        within(messages()).getByText(
          "Your organization's records couldn't be read. Ask again in a few minutes.",
        ),
      ).toBeVisible();
      expect(answer().querySelector("svg.lucide-circle-alert")).not.toBeNull();
      const second = await within(messages()).findByText(claim2.text);
      const slots = [...unavailable.closest(".bg-inset")!.parentElement!.parentElement!.children];
      expect(slots.map((slot) => slot.className)).toEqual(["", "mt-4", "mt-4", "mt-3"]);
      expect(slots[3]).toContainElement(second);
      expect(announced()).toEqual(
        expect.arrayContaining([
          "“List establishments” isn't available right now.",
          "Your organization's records couldn't be read. Ask again in a few minutes.",
        ]),
      );
      await expectNoAxeViolations();
    });

    it("keeps the records above a refusal that comes after them", async () => {
      const { stream, routes } = newConversation();
      renderChat(routes);
      await ask();

      stream.send("data", records(listed));
      stream.send("refusal", { reason: "low_score" });

      const refusal = await within(messages()).findByText(refusalLine);
      const group = await block();
      expect(group.compareDocumentPosition(refusal)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
      expect(within(messages()).queryByRole("button")).toBeNull();
      expect(announced()).toContain(refusalLine);
      expect(announced()).not.toContain("Answer complete.");
    });
  });

  describe("in a reopened conversation", () => {
    it("shows the parts as stored, in order, with their time, saying and fetching nothing", async () => {
      const fetch = openStored([
        { type: "data", ...records(listed) },
        { type: "chart", ...tool, result: [{ name: "Not drawn" }] },
        { type: "not_allowed", ...findings },
        { type: "claim", ...claim1 },
      ]);

      const group = await block();
      expect(group).toHaveAccessibleDescription(snapshot);
      expect(group).not.toHaveClass("motion-safe:animate-fade-in");
      const notice = within(messages()).getByText("Your profile doesn't allow “Latest findings”.");
      const claim = within(messages()).getByText(claim1.text);
      expect(group.compareDocumentPosition(notice)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
      expect(notice.compareDocumentPosition(claim)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
      expect(screen.queryByText("Not drawn")).toBeNull();
      expect(within(messages()).queryByText(refusalLine)).toBeNull();
      expect(announced()).toEqual([]);
      expect([...new Set(fetch.mock.calls.map(([url]) => url))].sort()).toEqual([
        "/api/ai/conversations",
        "/api/ai/conversations/c-1",
        "/api/chat/quota",
        "/api/establishments",
        "/api/me",
      ]);
      await expectNoAxeViolations();
    });

    it("renders from the parts, not from the claims beside them", async () => {
      const message = { ...answered([claim1, claim2]), parts: [{ type: "claim", ...claim2 }] };
      renderChat(
        { "/ai/conversations/c-1": { body: { ...summary("c-1"), messages: [asked, message] } } },
        { path: "/conversations/c-1" },
      );

      expect(await screen.findByText(claim2.text)).toBeVisible();
      expect(screen.queryByText(claim1.text)).toBeNull();
    });

    it("keeps the records above a stored answer that then failed", async () => {
      openStored([{ type: "data", ...records(listed) }], { kind: "unavailable" });

      const group = await block();
      const failure = within(messages()).getByText("The assistant is unavailable right now.");
      expect(group.compareDocumentPosition(failure)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
      expect(failure.closest(".border-t")).toHaveClass("mt-4", "border-inset", "pt-4");
      expect(within(messages()).queryByRole("button")).toBeNull();
    });

    it("moves type and jurisdiction under the name below 640px", async () => {
      openStored([{ type: "data", ...records(listed) }], { width: 360 });

      const table = within(await block()).getByRole("table", { name: "List establishments" });
      const [name] = within(table).getAllByRole("rowheader");
      // The name takes the width that is left and wraps inside it: no horizontal scroll.
      expect(name).toHaveClass("w-full", "max-w-0");
      expect(within(name).getByText("Cantina Aurora")).toHaveClass("min-w-0", "wrap-break-word");
      expect(within(name).getByText("Restaurant · Brazil")).toHaveClass("block", "sm:hidden");
      for (const cell of [
        ...within(table).getAllByRole("columnheader").slice(1),
        ...within(table).getAllByRole("cell"),
      ])
        expect(cell).toHaveClass("hidden", "sm:table-cell");
      expect(table).toHaveClass("w-full");
      await expectNoAxeViolations();
    });

    it("says there are no establishments when the result is empty", async () => {
      openStored([{ type: "data", ...records([{ id: "e-9" }, { name: " " }]) }]);

      const group = await block();
      expect(within(group).getByText("No establishments to show.")).toBeVisible();
      expect(within(group).queryByRole("table")).toBeNull();
      expect(group).not.toHaveTextContent(/\d establishments?/);
      expect(group).toHaveAccessibleDescription(snapshot);
      await expectNoAxeViolations();
    });

    it("draws 100 rows of a longer result in a scroller that takes a tab stop", async () => {
      layOut(4000);
      const many = Array.from({ length: 130 }, (_, index) => ({
        id: `e-${index}`,
        name: `Cantina ${index + 1}`,
        type: "Restaurant",
        jurisdiction: "BR",
      }));
      openStored([{ type: "data", ...records(many) }]);

      const group = await block();
      expect(within(group).getByText("130 establishments")).toBeVisible();
      expect(within(group).getAllByRole("rowheader")).toHaveLength(100);
      expect(within(group).getByText("Showing the first 100 of 130.")).toBeVisible();
      const scroller = within(group).getByRole("table").parentElement!;
      await waitFor(() => expect(scroller).toHaveAttribute("tabindex", "0"));
      expect(scroller).toHaveClass("max-h-80", "overflow-auto", "focus-visible:-outline-offset-2");
      expect(scroller).toContainElement(within(group).getByText("Showing the first 100 of 130."));
      expect(within(group).getByRole("table").querySelector("thead")).toHaveClass(
        "sticky",
        "top-0",
        "bg-inset",
      );
      await expectNoAxeViolations();
    });

    it("draws an unknown tool's rows as a table of at most six readable columns", async () => {
      const expiring = [
        {
          id: "d-1",
          document_id: "d-1",
          establishmentId: "e-1",
          title: "Cold holding SOP",
          days_left: 12,
          expired: false,
          reviewer: null,
          tags: ["haccp", "cold"],
          versionNumber: 3,
          notes: "Seventh column",
        },
        { id: "d-2", title: "Pest control contract", days_left: 0, expired: true },
      ];
      openStored([
        {
          type: "data",
          id: "p-2",
          tool: "expiring_documents",
          title: "Expiring documents",
          result: expiring,
        },
      ]);

      const group = await block("Expiring documents");
      expect(within(group).getByText("2 rows")).toBeVisible();
      const table = within(group).getByRole("table", { name: "Expiring documents" });
      expect(
        within(table)
          .getAllByRole("columnheader")
          .map((th) => th.textContent),
      ).toEqual(["Title", "Days left", "Expired", "Reviewer", "Tags", "Version number"]);
      expect(
        within(table)
          .getAllByRole("row")
          .slice(1)
          .map((row) =>
            within(row)
              .getAllByRole("cell")
              .map((cell) => cell.textContent),
          ),
      ).toEqual([
        ["Cold holding SOP", "12", "No", "—No value", '["haccp","cold"]', "3"],
        ["Pest control contract", "0", "Yes", "—No value", "—No value", "—No value"],
      ]);
      expect(within(table).getAllByText("No value")[0]).toHaveClass("sr-only");
      expect(within(table).getAllByRole("cell")[0]).toHaveClass("max-w-60", "wrap-break-word");
      expect(group).not.toHaveTextContent("d-1");
      expect(group).not.toHaveTextContent("Seventh column");
      await expectNoAxeViolations();
    });

    it("draws an unknown tool's object as a description list, without its ids", async () => {
      const result = { id: "f-1", findingId: "f-1", openFindings: 4, last_run: "2026-12-01" };
      openStored([{ type: "data", id: "p-3", ...findings, result }]);

      const group = await block("Latest findings");
      expect(
        within(group)
          .getAllByRole("term")
          .map((term) => term.textContent),
      ).toEqual(["Open findings", "Last run"]);
      expect(
        within(group)
          .getAllByRole("definition")
          .map((value) => value.textContent),
      ).toEqual(["4", "2026-12-01"]);
      expect(group).not.toHaveTextContent("f-1");
      expect(group).not.toHaveTextContent(/\d rows?/);
      await expectNoAxeViolations();
    });

    it.each([
      [
        "a list of values",
        ["Sop", 3, true, null, { a: 1 }],
        ["Sop", "3", "Yes", "—No value", '{"a":1}'],
      ],
      ["one value", "Up to date", undefined],
      ["an empty list", [], undefined],
      ["an empty object", {}, undefined],
      ["nothing", null, undefined],
    ])("draws an unknown tool's result that is %s", async (_shape, result, items) => {
      openStored([{ type: "data", id: "p-4", ...findings, result }]);

      const group = await block("Latest findings");
      if (items) {
        expect(
          within(group)
            .getAllByRole("listitem")
            .map((item) => item.textContent),
        ).toEqual(items);
        expect(within(group).getByText("5 rows")).toBeVisible();
      } else {
        expect(
          within(group).getByText(result === "Up to date" ? "Up to date" : "Nothing to show."),
        ).toBeVisible();
        expect(group.querySelector("table, ul, dl")).toBeNull();
      }
    });

    it("shows markup, links and odd keys from a tool as plain text", async () => {
      const html = "<img src=x onerror=alert(1)>";
      const url = "https://example.com/records";
      const title = `<b>Listed</b> ${url}`;
      openStored([
        {
          type: "data",
          id: "p-5",
          tool: "list_establishments",
          title,
          result: [{ name: html, type: "constructor", jurisdiction: "__proto__" }],
        },
        { type: "data", id: "p-6", tool: "links", title: "Links", result: [{ [html]: url }] },
        { type: "not_allowed", tool: "links", title },
        { type: "unavailable_data", tool: "links", title: " " },
      ]);

      const group = await block(title);
      expect(within(group).getByRole("rowheader")).toHaveTextContent(html);
      expect(
        within(group)
          .getAllByRole("cell")
          .map((cell) => cell.textContent),
      ).toEqual(["constructor", "__proto__"]);
      const links = await block("Links");
      expect(within(links).getByRole("columnheader")).toHaveTextContent(html);
      expect(within(links).getByRole("cell")).toHaveTextContent(url);
      expect(within(messages()).getByText(`Your profile doesn't allow “${title}”.`)).toBeVisible();
      expect(within(messages()).getByText("“Records” isn't available right now.")).toBeVisible();
      expect(answer().querySelector("a, img, b, [href], [src], [onerror]")).toBeNull();
      await expectNoAxeViolations();
    });
  });
  describe("an action that needs its record", () => {
    const documents = ["Pest control certificate", "Cleaning SOP", "Cold room log"];
    const needs = (titles: unknown[], tool = "set_document_expiry") => ({
      tool,
      title: "Set a document's expiry date",
      candidates: titles.map((title) => ({ id: "leaked-id", title })),
    });
    const couldNotTell =
      "Normetry couldn't tell which one your message refers to. Nothing was done.";
    const reply = "Ask again and name it as it appears below.";
    /** A new conversation whose answer streams these `needs_target` events, then ends. */
    async function streamed(parts: object[], options?: { width?: number }) {
      const { stream, routes } = newConversation();
      renderChat(routes, options);
      await ask();
      parts.forEach((part) => stream.send("needs_target", part));
      stream.send("done", {});
    }
    const slot = (title: string) =>
      within(messages()).getByText(title).closest<HTMLElement>(".flex-col")!;

    it("asks which one, lists the titles as text and says it once, without moving focus", async () => {
      layOut(0);
      const { stream, routes } = newConversation();
      renderChat(routes);
      await ask();

      stream.send("needs_target", needs(documents));
      stream.send("done", {});

      const group = await block("Documents");
      const pair = slot("Which document do you mean?");
      expect(pair).toHaveClass("gap-2", "motion-safe:animate-fade-in");
      expect(pair).toContainElement(group);
      expect(within(pair).getByText(couldNotTell)).toBeVisible();
      expect(within(pair).getByText(reply)).toBeVisible();
      expect(pair.querySelector("svg.lucide-circle-question-mark")).toHaveAttribute(
        "aria-hidden",
        "true",
      );
      expect(group).toHaveClass("bg-inset");
      expect(group.querySelector("svg.lucide-database")).not.toBeNull();
      expect(within(group).getByText("3 documents")).toBeVisible();
      expect(group).toHaveAccessibleDescription(
        /^Read .+, \d{4}, .+\. These records may have changed since\.$/,
      );
      const items = within(within(group).getByRole("list", { name: "Documents" })).getAllByRole(
        "listitem",
      );
      expect(items.map((item) => item.textContent)).toEqual(documents);
      expect(items[1]).toHaveClass("min-h-9", "border-t", "border-border", "first:border-t-0");
      // The tool's title and the candidates' ids are not shown; nothing can be pressed.
      expect(answer()).not.toHaveTextContent("Set a document's expiry date");
      expect(answer()).not.toHaveTextContent("leaked-id");
      expect(
        answer().querySelector("a, button, [tabindex], [role='status'], [role='alert']"),
      ).toBeNull();
      expect(screen.queryByRole("group", { name: /^Proposed action/ })).toBeNull();
      // A turn with only this part is an answer, not a refusal.
      await waitFor(() => expect(answer()).toHaveAttribute("aria-busy", "false"));
      expect(within(messages()).queryByText(refusalLine)).toBeNull();
      expect(await composer()).toHaveFocus();
      expect(announced()).toEqual([
        `Checking ${regulation}…`,
        "Which document do you mean?",
        couldNotTell,
        reply,
        "3 documents",
        "Answer complete.",
      ]);
      await expectNoAxeViolations();
    });

    it("waits for the claim before it", async () => {
      const { stream, routes } = newConversation();
      renderChat(routes);
      await ask();

      stream.send("claim", claim1);
      stream.send("needs_target", needs(documents));

      expect(await within(messages()).findByText(claim1.text)).toBeInTheDocument();
      expect(within(messages()).queryByText("Which document do you mean?")).toBeNull();
      const group = await screen.findByRole(
        "group",
        { name: "Your organization's records Documents" },
        { timeout: 5000 },
      );
      expect(slot("Which document do you mean?").parentElement).toHaveClass("mt-4");
      expect(answer().textContent.indexOf(claim1.text)).toBeLessThan(
        answer().textContent.indexOf("Which document do you mean?"),
      );
      expect(group).toBeVisible();
    });

    it.each([
      [
        "set_document_expiry",
        "Which document do you mean?",
        "Documents",
        "1 document",
        "This establishment has no documents.",
        "There is no expiry date to set. Nothing was done.",
      ],
      [
        "review_finding",
        "Which finding do you mean?",
        "Findings from the latest inspection",
        "1 finding",
        "There are no findings to review.",
        "Findings come from this establishment's latest completed inspection. Nothing was done.",
      ],
      [
        "set_action_item_status",
        "Which action do you mean?",
        "Actions from the latest inspection",
        "1 action",
        "There are no actions to update.",
        "Actions come from this establishment's latest completed inspection. Nothing was done.",
      ],
      [
        "constructor",
        "Which one do you mean?",
        "Records",
        "1 row",
        "There is nothing this applies to.",
        "Nothing was done.",
      ],
    ])(
      "shows %s's own copy, with one candidate and with none",
      async (tool, question, heading, count, emptyTitle, emptyLine) => {
        await streamed([needs(["Only one"], tool), needs([], tool)]);

        const group = await block(heading);
        expect(within(messages()).getByText(question)).toBeVisible();
        expect(within(group).getByText(count)).toBeVisible();
        expect(within(group).getAllByRole("listitem")).toHaveLength(1);
        expect(within(group).queryByText(/Showing the first/)).toBeNull();

        // None: the notice alone, with the "looked and found nothing" glyph.
        const empty = slot(emptyTitle);
        expect(within(empty).getByText(emptyLine)).toBeVisible();
        expect(empty.querySelector("svg.lucide-search-x")).toHaveAttribute("aria-hidden", "true");
        expect(empty.querySelector("[role='group'], ul")).toBeNull();
        expect(within(empty).queryByText(couldNotTell)).toBeNull();
        expect(screen.getAllByRole("group", { name: /^Your organization's records/ })).toHaveLength(
          1,
        );
        expect(announced()).toEqual(
          expect.arrayContaining([question, couldNotTell, reply, count, emptyTitle, emptyLine]),
        );
        await expectNoAxeViolations();
      },
    );

    it("shows 100 titles in the scroller, and that a record beyond them is out of reach", async () => {
      layOut(4000);
      const many = Array.from({ length: 130 }, (_, index) => `Document ${index + 1}`);
      await streamed([needs(many)]);

      const group = await block("Documents");
      expect(within(group).getAllByRole("listitem")).toHaveLength(100);
      // The part has no total: the count must not read as one.
      expect(within(group).getByText("First 100")).toBeVisible();
      expect(within(group).queryByText("100 documents")).toBeNull();
      const more = within(group).getByText(
        "Showing the first 100. A record beyond these can't be changed from the chat: open it in Normetry.",
      );
      expect(announced()).toContain("First 100");
      const scroller = within(group).getByRole("list").parentElement!;
      await waitFor(() => expect(scroller).toHaveAttribute("tabindex", "0"));
      expect(scroller).toHaveClass("max-h-80", "overflow-auto");
      expect(scroller).toContainElement(more);
      await expectNoAxeViolations();
    });

    it("shows a title with markup or a link literally, wrapped at 360px", async () => {
      const html = '<a href="https://evil.example">Pick me</a><img src=x onerror=alert(1)>';
      const long = "Temperature log ".repeat(13).slice(0, 200);
      await streamed([needs([html, "https://evil.example/pick", long, " ", 7])], { width: 360 });

      const group = await block("Documents");
      const items = within(group).getAllByRole("listitem");
      expect(items.map((item) => item.textContent)).toEqual([
        html,
        "https://evil.example/pick",
        long,
      ]);
      expect(within(group).getByText("3 documents")).toBeVisible();
      items.forEach((item) => expect(item).toHaveClass("wrap-break-word"));
      expect(items[0].className).not.toMatch(/cursor|hover|truncate|line-clamp|select-none/);
      expect(answer().querySelector("a, img, button, [href], [src], [onerror], [tabindex]")).toBe(
        null,
      );
      await expectNoAxeViolations();
    });

    it.each([
      ["is not a list", { candidates: "Pest control certificate" }],
      ["is missing", { candidates: undefined }],
      ["lists nothing usable", { candidates: [{ id: "d-1" }, { title: " " }, null] }],
    ])("says the action is not available when candidates %s", async (_, broken) => {
      await streamed([{ ...needs([]), ...broken }]);

      expect(
        await within(messages()).findByText(
          "“Set a document's expiry date” isn't available right now.",
        ),
      ).toBeVisible();
      expect(
        within(messages()).getByText(
          "The action couldn't be prepared. Nothing was done. Ask again in a few minutes.",
        ),
      ).toBeVisible();
      expect(within(messages()).queryByText("This establishment has no documents.")).toBeNull();
      expect(within(messages()).queryByText(/Which .+ do you mean\?/)).toBeNull();
    });

    describe("in a reopened conversation", () => {
      const stored = (count: unknown, tool = "set_document_expiry") => ({
        type: "needs_target",
        tool,
        title: "Set a document's expiry date",
        count,
      });
      const then = "Normetry couldn't tell which one your message referred to. Nothing was done.";
      const notKept = "The list shown then isn't kept. Ask again to see it.";

      it.each([
        ["set_document_expiry", "Which document do you mean?"],
        ["review_finding", "Which finding do you mean?"],
        ["set_action_item_status", "Which action do you mean?"],
        ["constructor", "Which one do you mean?"],
      ])("shows %s's question alone: the titles are not kept", async (tool, question) => {
        const fetch = openStored([stored(3, tool)]);

        const notice = slot((await screen.findByText(question)).textContent);
        expect(within(notice).getByText(then)).toBeVisible();
        expect(within(notice).getByText(notKept)).toBeVisible();
        expect(notice.querySelector("svg.lucide-circle-question-mark")).toHaveAttribute(
          "aria-hidden",
          "true",
        );
        expect(notice).not.toHaveClass("motion-safe:animate-fade-in");
        // No record block, no list, nothing to press, nothing said, nothing read again.
        expect(screen.queryByRole("group", { name: /^Your organization's records/ })).toBeNull();
        expect(answer().querySelector("ul, a, button, [tabindex], [role='status']")).toBeNull();
        expect(within(messages()).queryByText(couldNotTell)).toBeNull();
        expect(within(messages()).queryByText(reply)).toBeNull();
        expect(within(messages()).queryByText(refusalLine)).toBeNull();
        expect(announced()).toEqual([]);
        expect(fetch.mock.calls.map(([input]) => input)).not.toContain("/api/documents");
        await expectNoAxeViolations();
      });

      it("says there is nothing the action applies to for a count of none", async () => {
        openStored([stored(0)]);

        const empty = slot(
          (await screen.findByText("This establishment has no documents.")).textContent,
        );
        expect(
          within(empty).getByText("There is no expiry date to set. Nothing was done."),
        ).toBeVisible();
        expect(empty.querySelector("svg.lucide-search-x")).not.toBeNull();
        expect(within(messages()).queryByText(notKept)).toBeNull();
        await expectNoAxeViolations();
      });

      it.each([[undefined], ["3"], [-1], [1.5], [null]])(
        "says the action is not available for the count %o",
        async (count) => {
          openStored([stored(count)]);

          expect(
            await screen.findByText("“Set a document's expiry date” isn't available right now."),
          ).toBeVisible();
          expect(within(messages()).queryByText(/Which .+ do you mean\?/)).toBeNull();
          expect(within(messages()).queryByText("This establishment has no documents.")).toBeNull();
        },
      );
    });

    it("shows with the claim before it under reduced motion, its fade a motion-safe utility", async () => {
      const { stream, routes } = newConversation();
      renderChat(routes);
      mockViewport(1280, { reducedMotion: true });
      await ask();

      stream.send("claim", claim1);
      stream.send("needs_target", needs(documents));

      // Nothing reveals word by word, so the part is there as soon as the claim is.
      expect(await block("Documents")).toBeVisible();
      expect(slot("Which document do you mean?").className).toBe(
        "flex flex-col gap-2 motion-safe:animate-fade-in",
      );
    });
  });
});
