/* eslint-disable react-refresh/only-export-components -- E2E mount entry point. */
import { useState } from "react";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { SaleAssistPanel } from "../src/features/conversations/SaleAssistPanel";
import "../src/index.css";

function SaleAssistHarness() {
  const [conversationId, setConversationId] = useState<string | null>(null);
  const [queryClient] = useState(() => new QueryClient({ defaultOptions: { queries: { retry: false } } }));
  return (
    <QueryClientProvider client={queryClient}>
      <button onClick={() => setConversationId("conversation-a")}>Conversation A</button>
      <button onClick={() => setConversationId("conversation-b")}>Conversation B</button>
      <SaleAssistPanel conversationId={conversationId} platform="zalo" onUseDraft={() => undefined} />
    </QueryClientProvider>
  );
}

export function mountSaleAssistHarness(container: HTMLElement): void {
  createRoot(container).render(<SaleAssistHarness />);
}
