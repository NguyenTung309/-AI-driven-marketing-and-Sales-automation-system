import { expect, test, type Page, type Route, type WebSocketRoute } from "@playwright/test";
import { loginViaUi } from "./fixtures/auth";
import { installMockApi } from "./fixtures/mockApi";

const CONV_ID = "conv-reconnect-1";
const CONV_ID_2 = "conv-reconnect-2";
const INBOX_ID = "inbox-zalo-1";
const RS = String.fromCharCode(30); // SignalR JSON record separator (\x1e)

const TINY_PNG = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==",
  "base64",
);

interface MockSqlState {
  missedCommitted: boolean;
  allowReconnect: boolean;
  connectionCount: number;
  activeWs: WebSocketRoute | null;
  inboxApiCallsAfterUnmount: number;
  unmounted: boolean;
}

async function installReconnectMocks(page: Page) {
  const state: MockSqlState = {
    missedCommitted: false,
    allowReconnect: true,
    connectionCount: 0,
    activeWs: null,
    inboxApiCallsAfterUnmount: 0,
    unmounted: false,
  };

  await installMockApi(page, {
    user: {
      email: "admin@clawbot.local",
      password: "Admin@12345",
      displayName: "Admin",
      permissions: [
        "inbox:read",
        "inbox:write",
        "system:config",
        "content:read",
        "agents:read",
      ],
    },
  });

  await page.route("**/media/reconnect-ok.png", (route: Route) =>
    route.fulfill({ status: 200, contentType: "image/png", body: TINY_PNG }),
  );

  await page.route((url) => new URL(url).pathname.includes("/memories"), (route: Route) =>
    route.fulfill({ status: 200, contentType: "application/json", body: "[]" }),
  );

  await page.route("**/hubs/inbox/negotiate**", (route: Route) => {
    if (!state.allowReconnect) {
      return route.fulfill({ status: 503, contentType: "application/json", body: "{}" });
    }
    const token = `mock-token-${state.connectionCount + 1}`;
    return route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify({
        connectionId: `mock-conn-${state.connectionCount + 1}`,
        connectionToken: token,
        negotiateVersion: 1,
        availableTransports: [
          { transport: "WebSockets", transferFormats: ["Text", "Binary"] },
        ],
      }),
    });
  });

  await page.routeWebSocket("**/hubs/inbox**", (ws) => {
    if (!state.allowReconnect) {
      ws.close({ code: 1006, reason: "Simulated disconnect" });
      return;
    }
    state.connectionCount += 1;
    state.activeWs = ws;

    ws.onMessage((message) => {
      const text = typeof message === "string" ? message : message.toString("utf8");
      if (text.includes('"protocol":"json"')) {
        ws.send(`{}${RS}`);
      } else if (text.includes('"type":6')) {
        ws.send(`{"type":6}${RS}`);
      }
    });

    ws.onClose(() => {
      if (state.activeWs === ws) {
        state.activeWs = null;
      }
    });
  });

  await page.route("**/api/inbox/**", async (route: Route) => {
    if (state.unmounted) {
      state.inboxApiCallsAfterUnmount += 1;
    }
    const url = new URL(route.request().url());
    const path = url.pathname;

    if (path === "/api/inbox/channels") {
      return route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify([
          { id: INBOX_ID, name: "Zalo OA", platform: "zalo", externalPageId: "pzl_111", avatarUrl: null },
        ]),
      });
    }

    if (path === "/api/inbox/conversations/counts") {
      return route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify(
          state.missedCommitted
            ? { all: 2, open: 2, snoozed: 0, resolved: 0, escalated: 0 }
            : { all: 1, open: 1, snoozed: 0, resolved: 0, escalated: 0 },
        ),
      });
    }

    if (path === "/api/inbox/conversations") {
      const items = [
        {
          id: CONV_ID,
          platform: "zalo",
          externalThreadId: "pzl_111:pzl_111_222",
          status: "open",
          contactId: "contact-1",
          contactDisplayName: "Khach Reconnect",
          contactAvatarUrl: null,
          inboxId: INBOX_ID,
          inboxName: "Zalo OA",
          inboxAvatarUrl: null,
          assignedTo: null,
          lastMessageAt: state.missedCommitted ? "2026-12-04T06:05:00Z" : "2026-12-04T06:00:00Z",
          lastMessagePreview: state.missedCommitted ? "Anh san pham moi" : "Tin nhan ban dau",
          rowVersion: null,
          unreadCount: state.missedCommitted ? 3 : 1,
          aiAutoReplyEnabled: true,
        },
      ];
      if (state.missedCommitted) {
        items.push({
          id: CONV_ID_2,
          platform: "zalo",
          externalThreadId: "pzl_111:pzl_111_333",
          status: "open",
          contactId: "contact-2",
          contactDisplayName: "Khach Moi Trong Luc Mat Mang",
          contactAvatarUrl: null,
          inboxId: INBOX_ID,
          inboxName: "Zalo OA",
          inboxAvatarUrl: null,
          assignedTo: null,
          lastMessageAt: "2026-12-04T06:04:00Z",
          lastMessagePreview: "Hoi gia san pham",
          rowVersion: null,
          unreadCount: 1,
          aiAutoReplyEnabled: true,
        });
      }

      return route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify({
          items,
          nextCursor: null,
          total: items.length,
        }),
      });
    }

    if (path === `/api/inbox/conversations/${CONV_ID}`) {
      const messages = [
        {
          id: "msg-initial-1",
          direction: "in",
          senderType: "contact",
          senderUserId: null,
          content: "Tin nhan ban dau",
          contentType: "text",
          sentAt: "2026-12-04T06:00:00Z",
          senderDisplayName: "Khach Reconnect",
          senderAvatarUrl: null,
          attachmentUrl: null,
          status: "sent",
        },
      ];

      if (state.missedCommitted) {
        messages.push(
          {
            id: "msg-missed-text",
            direction: "in",
            senderType: "contact",
            senderUserId: null,
            content: "Tin nhan lo khi mat mang",
            contentType: "text",
            sentAt: "2026-12-04T06:03:00Z",
            senderDisplayName: "Khach Reconnect",
            senderAvatarUrl: null,
            attachmentUrl: null,
            status: "sent",
          },
          {
            id: "msg-missed-photo",
            direction: "in",
            senderType: "contact",
            senderUserId: null,
            content: "Anh san pham moi",
            contentType: "photo",
            sentAt: "2026-12-04T06:05:00Z",
            senderDisplayName: "Khach Reconnect",
            senderAvatarUrl: null,
            attachmentUrl: "http://127.0.0.1:15876/media/reconnect-ok.png",
            status: "sent",
          },
        );
      }

      return route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify({
          id: CONV_ID,
          platform: "zalo",
          externalThreadId: "pzl_111:pzl_111_222",
          status: "open",
          contactId: "contact-1",
          contactDisplayName: "Khach Reconnect",
          contactAvatarUrl: null,
          inboxId: INBOX_ID,
          inboxName: "Zalo OA",
          inboxAvatarUrl: null,
          assignedTo: null,
          lastMessageAt: state.missedCommitted ? "2026-12-04T06:05:00Z" : "2026-12-04T06:00:00Z",
          createdAt: "2026-12-04T05:50:00Z",
          rowVersion: null,
          aiAutoReplyEnabled: true,
          messages,
        }),
      });
    }

    return route.fulfill({ status: 200, contentType: "application/json", body: "{}" });
  });

  return state;
}

test.describe("Inbox SignalR reconnect catch-up from SQL", () => {
  test("refreshes list, counts, and active conversation detail on reconnect without page reload, preserves dedup, and cleans up on unmount", async ({
    page,
  }) => {
    const state = await installReconnectMocks(page);
    await loginViaUi(page);

    await page.goto("/inbox");
    await expect(page.getByText("Khach Reconnect").first()).toBeVisible();
    await page.getByText("Khach Reconnect").first().click();

    await expect(page.getByText("Tin nhan ban dau").first()).toBeVisible();
    await expect(page.getByText("1 hội thoại")).toBeVisible();
    const openCountWrap = page.getByText("Đang mở", { exact: true }).locator("..");
    await expect(openCountWrap).toContainText("1");
    await expect.poll(() => state.connectionCount).toBe(1);
    await expect.poll(() => state.activeWs !== null).toBe(true);

    // 1. Disconnect SignalR and commit missed text + media messages in backend SQL
    state.allowReconnect = false;
    state.activeWs?.close({ code: 1006, reason: "Network drop" });
    state.missedCommitted = true;

    // Wait briefly while disconnected, then allow SignalR automatic reconnect to succeed
    await page.waitForTimeout(300);
    state.allowReconnect = true;

    // 2. Wait for SignalR reconnect (connectionCount === 2)
    await expect.poll(() => state.connectionCount, { timeout: 15_000 }).toBe(2);

    // 3. Assert list, counts, and active detail refresh WITHOUT page reload
    await expect(page.getByText("2 hội thoại")).toBeVisible({ timeout: 10_000 });
    await expect(openCountWrap).toContainText("2");
    await expect(page.getByText("Khach Moi Trong Luc Mat Mang")).toBeVisible();

    // Active conversation detail: missed text + media appear ONCE with URL & caption
    await expect(page.getByText("Tin nhan lo khi mat mang")).toHaveCount(1);
    await expect(page.getByText("Anh san pham moi").first()).toBeVisible();
    await expect(page.locator('img[src="http://127.0.0.1:15876/media/reconnect-ok.png"]')).toHaveCount(1);

    // 4. Verify ID dedup if SignalR also replays a synthetic/duplicate event after reconnect
    state.activeWs?.send(
      JSON.stringify({
        type: 1,
        target: "message",
        arguments: [
          {
            conversationId: CONV_ID,
            messageId: "msg-missed-text",
            direction: "in",
            senderType: "contact",
            content: "Tin nhan lo khi mat mang",
            contentType: "text",
            sentAt: "2026-12-04T06:03:00Z",
            isSynthetic: true,
          },
        ],
      }) + RS,
    );
    await page.waitForTimeout(200);
    await expect(page.getByText("Tin nhan lo khi mat mang")).toHaveCount(1);

    // 5. Verify cleanup on unmount (SPA navigation away from /inbox)
    const wsBeforeNav = state.activeWs;
    state.unmounted = true;
    await page.getByRole("link", { name: /agents|trợ lý|tổng quan|dashboard/i }).first().click();
    await expect.poll(() => state.activeWs === null || state.activeWs !== wsBeforeNav, { timeout: 5_000 }).toBe(true);
    await page.waitForTimeout(300);
    expect(state.inboxApiCallsAfterUnmount).toBe(0);
  });
});
