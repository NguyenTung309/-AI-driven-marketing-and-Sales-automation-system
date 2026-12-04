import { expect, test, type Page, type Route } from "@playwright/test";
import { loginViaUi } from "./fixtures/auth";
import { installMockApi } from "./fixtures/mockApi";

const CONV_ID = "conv-media-1";
const INBOX_ID = "inbox-zalo-1";

// 1x1 transparent PNG
const TINY_PNG = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==",
  "base64",
);

async function installInboxMediaMocks(page: Page) {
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

  await page.route("**/media/ok.png", (route: Route) =>
    route.fulfill({ status: 200, contentType: "image/png", body: TINY_PNG }),
  );
  await page.route("**/media/sticker.png", (route: Route) =>
    route.fulfill({ status: 200, contentType: "image/png", body: TINY_PNG }),
  );
  await page.route("**/media/legacy.png", (route: Route) =>
    route.fulfill({ status: 200, contentType: "image/png", body: TINY_PNG }),
  );
  await page.route("**/media/broken.jpg", (route: Route) =>
    route.fulfill({ status: 404, contentType: "text/plain", body: "Not Found" }),
  );

  // Silence SignalR negotiate/websocket in mock mode
  await page.route("**/hubs/inbox**", (route: Route) =>
    route.fulfill({ status: 404, contentType: "application/json", body: "{}" }),
  );
  await page.route((url) => new URL(url).pathname.includes("/memories"), (route: Route) =>
    route.fulfill({ status: 200, contentType: "application/json", body: "[]" }),
  );

  await page.route("**/api/inbox/**", async (route: Route) => {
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

    if (path === "/api/inbox/daily-summary") {
      return route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify({ openCount: 1, unassignedCount: 0, escalatedCount: 0, resolvedTodayCount: 0 }),
      });
    }

    if (path === "/api/inbox/conversations/counts") {
      return route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify({ all: 1, open: 1, snoozed: 0, resolved: 0, escalated: 0 }),
      });
    }

    if (path === "/api/inbox/conversations") {
      return route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify({
          items: [
            {
              id: CONV_ID,
              platform: "zalo",
              externalThreadId: "pzl_111:pzl_111_222",
              status: "open",
              contactId: "contact-1",
              contactDisplayName: "Khach Media",
              contactAvatarUrl: null,
              inboxId: INBOX_ID,
              inboxName: "Zalo OA",
              inboxAvatarUrl: null,
              assignedTo: null,
              lastMessageAt: "2026-12-04T06:00:00Z",
              lastMessagePreview: "Tin media",
              rowVersion: null,
              unreadCount: 1,
              aiAutoReplyEnabled: true,
            },
          ],
          nextCursor: null,
          total: 1,
        }),
      });
    }

    if (path === `/api/inbox/conversations/${CONV_ID}`) {
      return route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify({
          id: CONV_ID,
          platform: "zalo",
          externalThreadId: "pzl_111:pzl_111_222",
          status: "open",
          contactId: "contact-1",
          contactDisplayName: "Khach Media",
          contactAvatarUrl: null,
          inboxId: INBOX_ID,
          inboxName: "Zalo OA",
          inboxAvatarUrl: null,
          assignedTo: null,
          lastMessageAt: "2026-12-04T06:00:00Z",
          createdAt: "2026-12-04T05:50:00Z",
          rowVersion: null,
          aiAutoReplyEnabled: true,
          messages: [
            {
              id: "msg-photo-caption",
              direction: "in",
              senderType: "contact",
              senderUserId: null,
              content: "Em gui anh san pham a",
              contentType: "photo",
              sentAt: "2026-12-04T06:00:01Z",
              senderDisplayName: "Khach Media",
              senderAvatarUrl: null,
              attachmentUrl: "http://127.0.0.1:15876/media/ok.png",
              status: "sent",
            },
            {
              id: "msg-sticker",
              direction: "in",
              senderType: "contact",
              senderUserId: null,
              content: "",
              contentType: "sticker",
              sentAt: "2026-12-04T06:00:02Z",
              senderDisplayName: "Khach Media",
              senderAvatarUrl: null,
              attachmentUrl: "http://127.0.0.1:15876/media/sticker.png",
              status: "sent",
            },
            {
              id: "msg-legacy-photo",
              direction: "in",
              senderType: "contact",
              senderUserId: null,
              content: "http://127.0.0.1:15876/media/legacy.png",
              contentType: "photo",
              sentAt: "2026-12-04T06:00:03Z",
              senderDisplayName: "Khach Media",
              senderAvatarUrl: null,
              attachmentUrl: null,
              status: "sent",
            },
            {
              id: "msg-video",
              direction: "in",
              senderType: "contact",
              senderUserId: null,
              content: "Video mo hop",
              contentType: "video",
              sentAt: "2026-12-04T06:00:04Z",
              senderDisplayName: "Khach Media",
              senderAvatarUrl: null,
              attachmentUrl: "https://cdn.example.com/demo.mp4",
              status: "sent",
            },
            {
              id: "msg-audio",
              direction: "in",
              senderType: "contact",
              senderUserId: null,
              content: "",
              contentType: "audio",
              sentAt: "2026-12-04T06:00:05Z",
              senderDisplayName: "Khach Media",
              senderAvatarUrl: null,
              attachmentUrl: "https://cdn.example.com/voice.ogg",
              status: "sent",
            },
            {
              id: "msg-doc",
              direction: "in",
              senderType: "contact",
              senderUserId: null,
              content: "bao-gia.pdf",
              contentType: "document",
              sentAt: "2026-12-04T06:00:06Z",
              senderDisplayName: "Khach Media",
              senderAvatarUrl: null,
              attachmentUrl: "https://cdn.example.com/bao-gia.pdf",
              status: "sent",
            },
            {
              id: "msg-broken-photo",
              direction: "in",
              senderType: "contact",
              senderUserId: null,
              content: "Anh bi hong link",
              contentType: "photo",
              sentAt: "2026-12-04T06:00:07Z",
              senderDisplayName: "Khach Media",
              senderAvatarUrl: null,
              attachmentUrl: "http://127.0.0.1:15876/media/broken.jpg",
              status: "sent",
            },
            {
              id: "msg-missing-video",
              direction: "in",
              senderType: "contact",
              senderUserId: null,
              content: "",
              contentType: "video",
              sentAt: "2026-12-04T06:00:08Z",
              senderDisplayName: "Khach Media",
              senderAvatarUrl: null,
              attachmentUrl: null,
              status: "sent",
            },
            {
              id: "msg-unknown-url",
              direction: "in",
              senderType: "contact",
              senderUserId: null,
              content: "File khac",
              contentType: "archive",
              sentAt: "2026-12-04T06:00:09Z",
              senderDisplayName: "Khach Media",
              senderAvatarUrl: null,
              attachmentUrl: "https://cdn.example.com/archive.zip",
              status: "sent",
            },
          ],
        }),
      });
    }

    return route.fulfill({ status: 200, contentType: "application/json", body: "{}" });
  });
}

test.describe("Inbox webhook media rendering", () => {
  test("renders caption + media, sticker attachmentUrl, legacy Content URL, video/audio/doc, broken fallback, and missing URL state", async ({
    page,
  }) => {
    await installInboxMediaMocks(page);
    await loginViaUi(page);

    await page.goto("/inbox");
    await page.getByText("Khach Media").first().click();

    // 1. Photo + caption: BOTH image and caption must be visible
    await expect(page.getByText("Em gui anh san pham a")).toBeVisible();
    await expect(page.locator('img[src="http://127.0.0.1:15876/media/ok.png"]')).toBeVisible();

    // 2. Sticker with attachmentUrl (empty content)
    await expect(page.locator('img[src="http://127.0.0.1:15876/media/sticker.png"]')).toBeVisible();

    // 3. Legacy photo with Content URL fallback (must NOT render URL as caption text)
    await expect(page.locator('img[src="http://127.0.0.1:15876/media/legacy.png"]')).toBeVisible();
    await expect(page.getByText("http://127.0.0.1:15876/media/legacy.png")).toHaveCount(0);

    // 4. Video + caption + fallback link
    await expect(page.getByText("Video mo hop")).toBeVisible();
    await expect(page.locator('video[src="https://cdn.example.com/demo.mp4"]')).toBeVisible();
    await expect(page.locator('a[href="https://cdn.example.com/demo.mp4"]')).toBeVisible();

    // 5. Audio + fallback link
    await expect(page.locator('audio[src="https://cdn.example.com/voice.ogg"]')).toBeVisible();
    await expect(page.locator('a[href="https://cdn.example.com/voice.ogg"]')).toBeVisible();

    // 6. Document
    await expect(page.getByText("bao-gia.pdf")).toBeVisible();
    await expect(page.locator('a[href="https://cdn.example.com/bao-gia.pdf"]')).toBeVisible();

    // 7. Broken photo: preserves caption, shows unavailable state + fallback link (never silently hides)
    await expect(page.getByText("Anh bi hong link")).toBeVisible();
    await expect(page.locator('a[href="http://127.0.0.1:15876/media/broken.jpg"]')).toBeVisible();
    await expect(page.getByTestId("media-unavailable").first()).toBeVisible();

    // 8. Missing video URL: shows unavailable state
    await expect(page.getByTestId("media-unavailable")).toHaveCount(2);

    // 9. Unknown contentType with valid attachmentUrl: renders caption + generic download link
    await expect(page.getByText("File khac")).toBeVisible();
    await expect(page.locator('a[href="https://cdn.example.com/archive.zip"]')).toBeVisible();
  });
});
