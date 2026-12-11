import { expect, test } from "@playwright/test";

test("sale assist does not request upsell on mount or conversation changes", async ({ page }) => {
  const upsellRequests: string[] = [];
  page.on("request", (request) => {
    if (request.url().includes("upsell")) upsellRequests.push(request.url());
  });
  await page.route("**/api/**", async (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path.includes("/summary/")) return route.fulfill({ status: 204 });
    return route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify(path.endsWith("/quick-replies") ? [] : {}),
    });
  });
  await page.goto("/login");
  await page.setContent('<div id="sale-assist-root"></div>');
  await page.addScriptTag({
    type: "module",
    content: `import { mountSaleAssistHarness } from "/e2e/sale-assist-harness.tsx";
      mountSaleAssistHarness(document.getElementById("sale-assist-root"));`,
  });
  await expect(page.getByRole("heading", { name: "Trợ lý tư vấn" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Tạo nháp AI" })).toBeDisabled();
  for (const conversation of ["A", "B"]) {
    const response = page.waitForResponse((res) => res.url().includes("/sale-assist/summary/"));
    await page.getByRole("button", { name: `Conversation ${conversation}` }).click();
    await response;
    await expect(page.getByRole("button", { name: "Tạo nháp AI" })).toBeEnabled();
    await expect(page.getByRole("button", { name: "Tóm tắt", exact: true })).toBeEnabled();
  }
  await expect(page.getByText(/gợi ý bán thêm|Lead tiềm năng khác/i)).toHaveCount(0);
  expect(upsellRequests).toEqual([]);
});

for (const viewport of [{ width: 1280, height: 900 }, { width: 390, height: 844 }]) {
  test(`AI typing is aligned right at ${viewport.width}px`, async ({ page }) => {
    await page.setViewportSize(viewport);
    await page.route("**/api/public/widget/*/bootstrap", (route) => route.fulfill({
      status: 503,
      contentType: "application/json",
      body: "{}",
    }));
    await page.goto("/chat-widget/default");
    const indicator = page.getByRole("status").filter({ hasText: "AI đang soạn phản hồi" });
    await expect(indicator).toBeVisible();
    const gaps = await indicator.evaluate((element) => {
      const content = element.lastElementChild!.getBoundingClientRect();
      const row = element.getBoundingClientRect();
      return { right: row.right - content.right, left: content.left - row.left };
    });
    expect(gaps.right).toBeLessThanOrEqual(1);
    expect(gaps.left).toBeGreaterThan(gaps.right);
  });
}
