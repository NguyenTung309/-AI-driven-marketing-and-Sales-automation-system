
import { useEffect, useRef, useState, type CSSProperties } from "react";
import { useParams } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { AxiosError } from "axios";
import { AppShell } from "@/shared/layout/AppShell";
import { PanelToggle } from "@/shared/layout/PanelToggle";
import { useCollapsed, usePersistentState } from "@/shared/layout/useCollapsed";
import {
  Alert,
  Card,
  InfiniteScrollSentinel,
  Input,
  StatusPill,
  useDebounce,
  useInfiniteList,
} from "@/shared/ui";
import { platformClasses } from "@/shared/theme/colors";
import { getMe } from "@/shared/api/auth";
import {
  approveConversationDraft,
  CONVERSATION_COUNTS_QUERY_KEY,
  getConversation,
  getConversationCounts,
  listConversations,
  listChannels,
  regenerateAiReply,
  rejectConversationDraft,
  retryConversationMessage,
  sendConversationMessage,
  setConversationAi,
  type ConversationCursorPage,
  type ConversationDetail,
  type ConversationListItem,
  type ConversationListResponse,
  type ConversationStatus,
  type InboxMessage,
} from "@/shared/api/inbox";
import { ContactMemoryPanel } from "./ContactMemoryPanel";
import { SaleAssistPanel } from "./SaleAssistPanel";
import { useInboxRealtime } from "./useInboxRealtime";
import { toUserFriendlyError } from "@/shared/utils/userText";

type StatusFilter = "all" | "open" | "escalated" | "resolved" | "mine";
type NoticeTone = "info" | "success" | "warning" | "error";

interface PageNotice {
  readonly tone: NoticeTone;
  readonly message: string;
}

const STATUS_FILTERS: readonly { value: StatusFilter; label: string; icon?: string }[] = [
  { value: "all", label: "Tất cả" },
  { value: "open", label: "AI đang chat", icon: "smart_toy" },
  { value: "escalated", label: "Cần hỗ trợ", icon: "warning" },
  { value: "mine", label: "Của tôi", icon: "person" },
  { value: "resolved", label: "Đã xử lý", icon: "task_alt" },
];



function toStatusTone(status: ConversationStatus) {
  if (status === "resolved") return "neutral";
  if (status === "escalated") return "warning";
  return "success";
}

function statusLabel(status: ConversationStatus): string {
  if (status === "resolved") return "Đã xử lý";
  if (status === "escalated") return "Cần người hỗ trợ";
  if (status === "open") return "AI đang chat";
  return status;
}

// Badge theo cờ AI thật của hội thoại: open + AI bật -> "AI đang chat"; open + AI tắt -> sale đang cầm
function conversationBadge(conversation: { status: ConversationStatus; aiAutoReplyEnabled: boolean }): {
  tone: ReturnType<typeof toStatusTone>;
  label: string;
} {
  if (conversation.status === "open" && !conversation.aiAutoReplyEnabled) {
    return { tone: "neutral", label: "Sale phụ trách" };
  }
  return { tone: toStatusTone(conversation.status), label: statusLabel(conversation.status) };
}

function platformLabel(platform: string): string {
  const value = platform.toLowerCase();
  if (value.includes("facebook") || value === "fb") return "Facebook";
  if (value.includes("zalo") || value === "zl") return "Zalo OA";
  if (value.includes("web")) return "Khung chat web";
  return platform || "Omnichannel";
}

function platformMark(platform: string): string {
  const label = platformLabel(platform);
  if (label === "Facebook") return "FB";
  if (label === "Zalo OA") return "Z";
  if (label === "Khung chat web") return "W";
  return label.slice(0, 2).toUpperCase();
}

function formatRelative(value: string | null): string {
  if (!value) return "Chưa có";
  const at = new Date(value).getTime();
  const diff = Date.now() - at;
  if (Number.isNaN(at)) return value;
  const mins = Math.max(0, Math.round(diff / 60000));
  if (mins < 1) return "Vừa xong";
  if (mins < 60) return `${mins}p trước`;
  const hours = Math.round(mins / 60);
  if (hours < 24) return `${hours}h trước`;
  return new Intl.DateTimeFormat("vi-VN", { day: "2-digit", month: "2-digit" }).format(new Date(value));
}

function formatTime(value: string): string {
  return new Intl.DateTimeFormat("vi-VN", { hour: "2-digit", minute: "2-digit" }).format(new Date(value));
}

function customerName(conversation: ConversationListItem | ConversationDetail): string {
  return conversation.contactDisplayName?.trim() || "Khách chưa định danh";
}

function isOutbound(message: InboxMessage): boolean {
  return message.direction === "out" || message.senderType === "user" || message.senderType === "agent";
}

// Tin nhắn hệ thống (vd cảnh báo hội thoại idle) — không thuộc bên nào, render căn giữa kiểu Zalo.
function isSystemMessage(message: InboxMessage): boolean {
  return message.senderType === "system" || message.direction === "system";
}

function errorMessage(error: unknown): string {
  if (error instanceof AxiosError) {
    if (error.response?.status === 404) return "Không tìm thấy hội thoại.";
    if (error.response?.status === 401) return "Phiên đăng nhập hết hạn hoặc thiếu quyền truy cập.";
    const apiMessage = error.response?.data as { message?: unknown } | undefined;
    if ((error.response?.status === 400 || error.response?.status === 409) && typeof apiMessage?.message === "string") {
      return apiMessage.message;
    }
    if (error.response?.status === 400) return "Thông tin gửi lên chưa hợp lệ. Vui lòng kiểm tra lại.";
    if (error.response?.status === 409) return "Dữ liệu đã thay đổi bởi người khác. Vui lòng tải lại hội thoại.";
  }
  return toUserFriendlyError(error, "Không thể kết nối dữ liệu. Vui lòng thử lại.");
}

interface FilterChipProps {
  readonly active: boolean;
  readonly label: string;
  readonly icon?: string;
  readonly onClick: () => void;
}

function FilterChip({ active, label, icon, onClick }: FilterChipProps) {
  return (
    <button
      type="button"
      onClick={onClick}
      title={label}
      className={[
        "inline-flex max-w-[9rem] shrink-0 items-center gap-1 rounded-full border px-2.5 py-0.5 text-label-sm font-semibold transition-colors",
        active
          ? "border-primary/20 bg-primary/10 text-primary"
          : "border-outline bg-surface-container-lowest text-on-surface-variant hover:bg-surface-container-low",
      ].join(" ")}
    >
      {icon ? <span aria-hidden="true" className="material-symbols-outlined text-[14px] shrink-0">{icon}</span> : null}
      <span className="truncate">{label}</span>
    </button>
  );
}

interface ConversationRowProps {
  readonly conversation: ConversationListItem;
  readonly selected: boolean;
  readonly onSelect: () => void;
}

function ConversationRow({ conversation, selected, onSelect }: ConversationRowProps) {
  const name = customerName(conversation);
  return (
    <button
      type="button"
      onClick={onSelect}
      className={[
        "relative w-full border-b border-surface-variant px-3 py-2.5 text-left transition-colors hover:bg-surface-container-low",
        selected ? "bg-primary/5" : "bg-surface-container-lowest",
      ].join(" ")}
    >
      {selected ? <span className="absolute left-0 top-0 h-full w-1 bg-primary" /> : null}
      <div className="flex items-start gap-2.5">
        {conversation.contactAvatarUrl ? (
          <img
            src={conversation.contactAvatarUrl}
            alt=""
            className="size-9 rounded-full object-cover shrink-0"
            onError={(e) => { (e.target as HTMLImageElement).style.display = "none"; }}
          />
        ) : (
          <div
            className={`flex size-9 shrink-0 items-center justify-center rounded-lg border text-[11px] font-bold ${platformClasses(
              conversation.platform
            )}`}
          >
            {platformMark(conversation.platform)}
          </div>
        )}
        <div className="min-w-0 flex-1">
          <div className="mb-0.5 flex items-start justify-between gap-2">
            <h3 className="truncate text-body-md font-bold text-on-surface">{name}</h3>
            <span className="shrink-0 text-label-sm text-on-surface-variant">
              {formatRelative(conversation.lastMessageAt)}
            </span>
          </div>
          <p className="truncate text-label-sm text-on-surface-variant">
            {conversation.lastMessagePreview || "Chưa có tin nhắn mới"}
          </p>
          <div className="mt-1.5 flex flex-wrap items-center gap-1.5">
            <StatusPill tone={conversationBadge(conversation).tone}>{conversationBadge(conversation).label}</StatusPill>
            <span className="rounded bg-surface-container px-1.5 py-0.5 text-label-sm font-semibold text-secondary">
              {platformLabel(conversation.platform)}
            </span>
            {conversation.unreadCount > 0 ? (
              <span className="rounded-full bg-primary px-1.5 py-0.5 text-label-sm font-bold text-on-primary">
                {conversation.unreadCount}
              </span>
            ) : null}
          </div>
        </div>
      </div>
    </button>
  );
}

// Nhãn hệ thống căn giữa, xám nhạt (kiểu Zalo) — dùng cho tin nhắn senderType/direction = "system".
function SystemNotice({ content }: { readonly content: string }) {
  return (
    <div className="flex justify-center py-1">
      <span className="max-w-[80%] rounded-full bg-surface-variant/60 px-3 py-1 text-center text-label-sm text-on-surface-variant">
        {content}
      </span>
    </div>
  );
}

interface MessageBubbleProps {
  readonly message: InboxMessage;
  readonly contactAvatarUrl: string | null;
  readonly contactDisplayName: string | null;
  readonly onApproveDraft?: (messageId: string) => void;
  readonly onRejectDraft?: (messageId: string) => void;
  readonly draftActionBusy?: boolean;
  readonly onRetryMessage?: (messageId: string) => void;
  readonly retrying?: boolean;
  readonly retryError?: string | null;
  readonly onRegenerateReply?: () => void;
  readonly regenerating?: boolean;
}

function messageDeliveryTone(status: InboxMessage["status"]): string {
  if (status === "pending_approval" || status === "pending_send") return "font-semibold text-warning";
  if (status === "blocked" || status === "send_failed") return "font-semibold text-error";
  return "text-on-surface-variant";
}

function messageDeliveryLabel(message: InboxMessage, outbound: boolean, byAi: boolean): string {
  if (message.status === "pending_approval") return " - Chờ duyệt (chưa gửi)";
  if (message.status === "pending_send") return " - Đang gửi";
  if (message.status === "send_failed") return " - Gửi thất bại";
  if (message.status === "blocked") return " - Đã chặn (không gửi)";
  if (byAi) return " - AI trả lời";
  return outbound ? " - Đã gửi" : "";
}

function MessageBubble({
  message,
  contactAvatarUrl,
  contactDisplayName,
  onApproveDraft,
  onRejectDraft,
  draftActionBusy,
  onRetryMessage,
  retrying = false,
  retryError = null,
  onRegenerateReply,
  regenerating = false,
}: MessageBubbleProps) {
  const outbound = isOutbound(message);
  const byAi = message.senderType === "ai" || message.senderType === "bot" || message.senderType === "agent";
  const avatarUrl = message.senderAvatarUrl || contactAvatarUrl;
  const displayName = message.senderDisplayName || contactDisplayName;
  return (
    <div className={`flex gap-3 ${outbound ? "justify-end" : "justify-start"}`}>
      {!outbound ? (
        avatarUrl ? (
          <img
            src={avatarUrl}
            alt=""
            className="size-8 rounded-full object-cover shrink-0"
            onError={(e) => { (e.target as HTMLImageElement).style.display = "none"; }}
          />
        ) : (
          <div className="flex size-8 shrink-0 items-center justify-center rounded-full bg-surface-variant text-label-sm font-bold text-secondary">
            {(displayName?.charAt(0) || "K").toUpperCase()}
          </div>
        )
      ) : null}
      <div
        className={[
          "max-w-[78%] rounded-2xl border p-3 shadow-[0_2px_4px_rgba(15,23,42,0.04)]",
          outbound
            ? byAi
              ? "rounded-tr-sm border-tertiary/20 bg-tertiary/5"
              : "rounded-tr-sm border-primary/20 bg-primary/10"
            : "rounded-tl-sm border-surface-variant bg-white dark:bg-[#242526]",
        ].join(" ")}
      >
        <div className={`text-label-sm font-semibold mb-1 ${outbound ? "text-primary dark:text-primary-light" : "text-on-surface-variant"}`}>
          {outbound
            ? (message.senderDisplayName ?? (byAi ? "AI Agent" : message.senderType === "system" ? "Hệ thống" : "Nhân viên"))
            : (message.senderDisplayName ?? contactDisplayName ?? "Khách hàng")}
        </div>
        {message.contentType === "photo" && (message.attachmentUrl || message.content) ? (
          <img src={message.attachmentUrl || message.content} alt="Anh dinh kem" className="max-h-48 rounded-lg object-cover" onError={(e) => { (e.target as HTMLImageElement).style.display = "none"; }} />
        ) : message.contentType === "sticker" && message.content ? (
          <img src={message.content} alt="Sticker" className="max-h-24 object-contain" onError={(e) => { (e.target as HTMLImageElement).style.display = "none"; }} />
        ) : message.contentType === "document" ? (
          <div className="flex items-center gap-2 rounded-lg border border-outline bg-surface p-2">
            <span aria-hidden="true" className="material-symbols-outlined text-[20px] text-secondary">description</span>
            <span className="text-body-md text-on-surface">{message.content}</span>
            {message.attachmentUrl && (
              <a href={message.attachmentUrl} target="_blank" rel="noopener noreferrer" className="text-label-sm text-primary underline ml-1">Tai ve</a>
            )}
          </div>
        ) : message.contentType === "video" && message.attachmentUrl ? (
          <video controls src={message.attachmentUrl} className="max-h-48 rounded-lg" />
        ) : message.contentType === "audio" ? (
          <div className="flex items-center gap-2">
            <span aria-hidden="true" className="material-symbols-outlined text-[20px] text-secondary">headphones</span>
            {message.attachmentUrl ? (
              <audio controls src={message.attachmentUrl} className="max-w-[200px]" />
            ) : (
              <span className="text-body-md text-on-surface">Am thanh</span>
            )}
          </div>
        ) : message.contentType === "call_missed" ? (
          <div className="flex items-center gap-2 text-body-md text-on-surface-variant">
            <span aria-hidden="true" className="material-symbols-outlined text-[18px] text-error">call_missed</span>
            {message.content}
          </div>
        ) : (
          <p className="whitespace-pre-wrap break-words text-body-md text-on-surface">{message.content}</p>
        )}
        <span
          role="status"
          aria-live="polite"
          className={`mt-1 block text-label-sm ${messageDeliveryTone(message.status)} ${outbound ? "text-right" : ""}`}
        >
          {formatTime(message.sentAt)}
          {messageDeliveryLabel(message, outbound, byAi)}
        </span>
        {outbound && byAi && (message.status === "send_failed" || retrying) && onRetryMessage ? (
          <div className="mt-2 flex flex-col items-end gap-1">
            <button
              type="button"
              disabled={retrying}
              onClick={() => onRetryMessage(message.id)}
              aria-label={retrying ? "Đang gửi lại tin nhắn" : "Gửi lại tin nhắn thất bại"}
              className="inline-flex items-center gap-1 rounded border border-error/40 px-2.5 py-1 text-label-sm font-semibold text-error transition-colors hover:bg-error/10 disabled:cursor-wait disabled:opacity-50"
            >
              <span
                aria-hidden="true"
                className={`material-symbols-outlined text-[15px] ${retrying ? "animate-spin" : ""}`}
              >
                {retrying ? "progress_activity" : "refresh"}
              </span>
              {retrying ? "Đang gửi lại…" : "Gửi lại"}
            </button>
            {retryError ? (
              <span aria-live="polite" className="max-w-xs text-right text-label-sm text-error">
                {retryError}
              </span>
            ) : null}
          </div>
        ) : null}
        {message.status === "pending_approval" && onApproveDraft && onRejectDraft ? (
          <div className="mt-2 flex justify-end gap-2">
            <button
              type="button"
              disabled={draftActionBusy}
              onClick={() => onRejectDraft(message.id)}
              className="rounded border border-error/40 px-2.5 py-1 text-label-sm font-semibold text-error hover:bg-error/10 disabled:opacity-50"
            >
              Bỏ tin này
            </button>
            <button
              type="button"
              disabled={draftActionBusy}
              onClick={() => onApproveDraft(message.id)}
              className="rounded bg-primary px-2.5 py-1 text-label-sm font-semibold text-on-primary hover:bg-primary-hover disabled:opacity-50"
            >
              Duyệt & gửi
            </button>
          </div>
        ) : null}
        {outbound && byAi && message.status === "blocked" && onRegenerateReply ? (
          <div className="mt-2 flex justify-end">
            <button
              type="button"
              disabled={regenerating}
              onClick={onRegenerateReply}
              aria-label="Tạo lại phản hồi AI cho tin khách đang chờ"
              className="inline-flex items-center gap-1 rounded border border-tertiary/40 px-2.5 py-1 text-label-sm font-semibold text-tertiary transition-colors hover:bg-tertiary/10 disabled:cursor-wait disabled:opacity-50"
            >
              <span
                aria-hidden="true"
                className={`material-symbols-outlined text-[15px] ${regenerating ? "animate-spin" : ""}`}
              >
                {regenerating ? "progress_activity" : "autorenew"}
              </span>
              {regenerating ? "Đang soạn lại…" : "Tạo lại phản hồi AI"}
            </button>
          </div>
        ) : null}
      </div>
      {outbound ? (
        <div
          className={[
            "flex size-8 shrink-0 items-center justify-center rounded-full border text-xs font-bold",
            byAi ? "border-tertiary/20 bg-tertiary/10 text-tertiary" : "border-primary/20 bg-primary text-on-primary",
          ].join(" ")}
        >
          <span aria-hidden="true" className="material-symbols-outlined text-[16px]">{byAi ? "smart_toy" : "support_agent"}</span>
        </div>
      ) : null}

    </div>
  );
}

interface ChatPanelProps {
  readonly conversation: ConversationDetail | undefined;
  readonly isLoading: boolean;
  readonly error: unknown;
  readonly draft: string;
  readonly onDraftChange: (value: string) => void;
  readonly onSubmit: () => void;
  readonly sending: boolean;
  readonly onToggleAi: (enabled: boolean) => void;
  readonly aiToggling: boolean;
  readonly onApproveDraft: (messageId: string) => void;
  readonly onRejectDraft: (messageId: string) => void;
  readonly draftActionBusy: boolean;
  readonly onRetryMessage: (messageId: string) => void;
  readonly retryingMessageIds: ReadonlySet<string>;
  readonly retryErrors: Readonly<Record<string, string>>;
  readonly onRegenerateReply: () => void;
  readonly regenerating: boolean;
  readonly onOpenContext?: () => void;
  readonly contextOpen?: boolean;
  readonly isAiTyping: boolean;
}

// Bong bóng "AI đang soạn phản hồi" — hiện khi nhận event typing từ InboxHub, tự ẩn khi tin AI về.
function AiTypingIndicator() {
  return (
    <div role="status" className="flex justify-end items-center gap-2 text-on-surface-variant">
      <div className="flex size-6 items-center justify-center rounded-full bg-primary-fixed text-primary-container">
        <span aria-hidden="true" className="material-symbols-outlined text-[14px]">smart_toy</span>
      </div>
      <div className="flex items-center gap-2 rounded-lg rounded-tr-sm border border-outline-variant/30 bg-surface-container p-2">
        <span className="text-label-sm italic text-on-surface-variant">AI đang soạn phản hồi</span>
        <div className="flex items-center gap-1">
          {[0, 1, 2].map((item) => (
            <span
              className="size-1.5 animate-pulse rounded-full bg-primary-container"
              key={item}
              style={{ animationDelay: `${item * 130}ms` }}
            />
          ))}
        </div>
      </div>
    </div>
  );
}

function ChatPanel({
  conversation,
  isLoading,
  error,
  draft,
  onDraftChange,
  onSubmit,
  sending,
  onToggleAi,
  aiToggling,
  onApproveDraft,
  onRejectDraft,
  draftActionBusy,
  onRetryMessage,
  retryingMessageIds,
  retryErrors,
  onRegenerateReply,
  regenerating,
  onOpenContext,
  contextOpen,
  isAiTyping,
}: ChatPanelProps) {
  const messagesRef = useRef<HTMLDivElement | null>(null);
  const conversationId = conversation?.id ?? null;
  const messageCount = conversation?.messages.length ?? 0;

  // Giong Zalo: mo hoi thoai la neo o tin moi nhat (cuoi danh sach)
  useEffect(() => {
    const el = messagesRef.current;
    if (el) el.scrollTop = el.scrollHeight;
  }, [conversationId]);

  // Tin moi den (hoac bong bong AI typing hien ra): chi keo xuong khi dang o gan day,
  // khong giat khi dang doc lich su
  useEffect(() => {
    const el = messagesRef.current;
    if (!el) return;
    const nearBottom = el.scrollHeight - el.scrollTop - el.clientHeight < 240;
    if (nearBottom) el.scrollTop = el.scrollHeight;
  }, [messageCount, isAiTyping]);

  if (isLoading) {
    return (
      <section className="flex h-full min-h-[420px] min-w-0 flex-col rounded-lg border border-outline bg-surface-container-lowest lg:min-h-0">
        <div className="m-auto text-body-md text-on-surface-variant">Đang tải hội thoại...</div>
      </section>
    );
  }

  if (error) {
    return (
      <section className="flex h-full min-h-[420px] min-w-0 flex-col rounded-lg border border-outline bg-surface-container-lowest lg:min-h-0">
        <div className="m-auto max-w-md text-center">
          <span aria-hidden="true" className="material-symbols-outlined text-[40px] text-error">error</span>
          <p className="mt-3 text-body-md text-on-surface">{errorMessage(error)}</p>
        </div>
      </section>
    );
  }

  if (!conversation) {
    return (
      <section className="flex h-full min-h-[420px] min-w-0 flex-col rounded-lg border border-outline bg-surface-container-lowest lg:min-h-0">
        <div className="m-auto max-w-md text-center">
          <span aria-hidden="true" className="material-symbols-outlined text-[44px] text-on-surface-variant">forum</span>
          <h2 className="mt-3 text-headline-sm">Chưa có hội thoại</h2>
          <p className="mt-2 text-body-md text-on-surface-variant">
            Khi có dữ liệu hội thoại mới, nội dung chat sẽ hiển thị tại đây.
          </p>
        </div>
      </section>
    );
  }

  return (
    <section className="flex h-full min-h-[420px] min-w-0 flex-col overflow-hidden rounded-lg border border-outline bg-surface-container-lowest lg:min-h-0">
      {conversation.status === "escalated" ? (
        <div className="flex items-center justify-between bg-warning px-3 py-1.5 text-label-sm font-semibold text-white sm:px-4 sm:text-label-lg">
          <span className="flex items-center gap-2">
            <span aria-hidden="true" className="material-symbols-outlined text-[18px]">warning</span>
            Hội thoại đang cần người hỗ trợ trực tiếp.
          </span>
        </div>
      ) : null}

      <header className="flex shrink-0 items-center justify-between gap-2 border-b border-outline bg-white px-3 py-2.5 sm:px-4">
        <div className="flex min-w-0 items-center gap-2.5">
          <div
            className={`flex size-9 shrink-0 items-center justify-center rounded-full border text-sm font-bold ${platformClasses(
              conversation.platform
            )}`}
          >
            {platformMark(conversation.platform)}
          </div>
          <div className="min-w-0">
            <h2 className="flex items-center gap-1.5 text-headline-sm">
              <span className="truncate">{customerName(conversation)}</span>
              <span className="hidden shrink-0 rounded bg-surface-container px-1.5 py-0.5 text-label-sm font-semibold text-secondary sm:inline">
                {platformLabel(conversation.platform)}
              </span>
            </h2>
            <p className="truncate text-label-sm text-on-surface-variant" title={conversation.externalThreadId || undefined}>
              {conversationBadge(conversation).label}
            </p>
          </div>
        </div>
        <div className="flex shrink-0 items-center gap-2">
          {/* Cong tac "AI dang chat": bat/tat auto-reply cho rieng hoi thoai nay */}
          <label className="flex cursor-pointer select-none items-center gap-1.5 text-label-sm font-semibold text-secondary" title="AI đang chat">
            <span aria-hidden="true" className="material-symbols-outlined text-[18px]">smart_toy</span>
            <span className="hidden lg:inline">AI</span>
            <button
              type="button"
              role="switch"
              aria-checked={conversation.aiAutoReplyEnabled}
              disabled={aiToggling}
              onClick={() => onToggleAi(!conversation.aiAutoReplyEnabled)}
              className={[
                "relative h-5 w-9 rounded-full transition-colors",
                conversation.aiAutoReplyEnabled ? "bg-primary" : "bg-surface-variant",
                aiToggling ? "opacity-60" : "",
              ].join(" ")}
            >
              <span
                className={[
                  "absolute top-0.5 size-4 rounded-full bg-white shadow transition-all",
                  conversation.aiAutoReplyEnabled ? "left-[18px]" : "left-0.5",
                ].join(" ")}
              />
            </button>
          </label>
          <StatusPill tone={conversationBadge(conversation).tone}>{conversationBadge(conversation).label}</StatusPill>
          {onOpenContext ? (
            <button
              type="button"
              onClick={onOpenContext}
              aria-pressed={contextOpen}
              title="Thông tin khách hàng"
              className={[
                "inline-flex size-9 items-center justify-center rounded-lg border transition-colors 2xl:hidden",
                contextOpen
                  ? "border-primary/30 bg-primary/10 text-primary"
                  : "border-outline text-secondary hover:bg-surface-container-low",
              ].join(" ")}
            >
              <span aria-hidden="true" className="material-symbols-outlined text-[20px]">person</span>
            </button>
          ) : null}
        </div>
      </header>

      <div ref={messagesRef} className="flex-1 space-y-3 overflow-y-auto bg-surface p-4">
        {conversation.messages.length === 0 ? (
          <div className="rounded-lg border border-dashed border-outline bg-white p-6 text-center text-body-md text-on-surface-variant">
            Chưa có tin nhắn trong hội thoại này.
          </div>
        ) : (
          conversation.messages.map((message, index) =>
            isSystemMessage(message) ? (
              <SystemNotice key={`sys-${index}-${message.sentAt}`} content={message.content} />
            ) : (
              <MessageBubble
                key={message.id}
                message={message}
                contactAvatarUrl={conversation.contactAvatarUrl}
                contactDisplayName={conversation.contactDisplayName}
                onApproveDraft={onApproveDraft}
                onRejectDraft={onRejectDraft}
                draftActionBusy={draftActionBusy}
                onRetryMessage={onRetryMessage}
                retrying={retryingMessageIds.has(message.id)}
                retryError={retryErrors[message.id] ?? null}
                onRegenerateReply={onRegenerateReply}
                regenerating={regenerating}
              />
            )
          )
        )}
        {isAiTyping ? <AiTypingIndicator /> : null}
      </div>

      <footer className="shrink-0 border-t border-outline bg-white p-2 sm:p-3">
        <div className="flex items-end gap-2 rounded-xl border border-outline bg-surface-container-low p-1.5 focus-within:border-primary focus-within:ring-1 focus-within:ring-primary">
          <textarea
            value={draft}
            onChange={(event) => onDraftChange(event.target.value)}
            onKeyDown={(event) => {
              // Enter = gửi (trừ khi đang gõ IME); Shift+Enter = xuống dòng.
              if (event.key === "Enter" && !event.shiftKey && !event.nativeEvent.isComposing) {
                event.preventDefault();
                onSubmit();
              }
            }}
            rows={1}
            className="max-h-32 min-h-[36px] flex-1 resize-none bg-transparent py-1.5 text-body-md text-on-surface outline-none"
            placeholder="Nhập tin nhắn hỗ trợ..."
          />
          <button
            type="button"
            onClick={onSubmit}
            disabled={!draft.trim() || sending}
            className="mb-0.5 flex size-9 shrink-0 items-center justify-center rounded-lg bg-primary text-on-primary transition-colors hover:bg-primary-hover disabled:opacity-50"
            aria-label="Gửi tin nhắn"
          >
            <span aria-hidden="true" className="material-symbols-outlined text-[20px]">send</span>
          </button>
        </div>
      </footer>
    </section>
  );
}

interface ContextPanelProps {
  readonly conversation: ConversationDetail | undefined;
  readonly onUseSaleAssistDraft: (value: string) => void;
  readonly onNotify: (message: string, tone?: NoticeTone) => void;
}

function ContextPanel({
  conversation,
  onUseSaleAssistDraft,
  onNotify,
  onClose,
  onCollapse,
}: ContextPanelProps & { readonly onClose?: () => void; readonly onCollapse?: () => void }) {
  const [failedAvatarUrl, setFailedAvatarUrl] = useState<string | null>(null);
  const avatarUrl = conversation?.contactAvatarUrl ?? null;
  const showAvatar = Boolean(avatarUrl && failedAvatarUrl !== avatarUrl);
  return (
    <aside className="flex min-h-0 min-w-0 flex-col gap-3 overflow-y-auto overflow-x-hidden 2xl:h-full">
      <Card>
        <div className="mb-3 flex items-center justify-between gap-2">
          <div className="flex min-w-0 items-center gap-1">
            {onCollapse ? (
              <PanelToggle
                collapsed={false}
                onToggle={onCollapse}
                side="right"
                label="Ẩn thông tin khách hàng"
                className="-ml-1.5 text-secondary hover:bg-surface-container-low"
              />
            ) : null}
            <h3 className="text-label-caps uppercase text-secondary">Thông tin khách hàng</h3>
          </div>
          {onClose ? (
            <button
              type="button"
              onClick={onClose}
              className="inline-flex size-8 items-center justify-center rounded-lg text-secondary hover:bg-surface-container-low 2xl:hidden"
              aria-label="Đóng panel"
            >
              <span aria-hidden="true" className="material-symbols-outlined text-[20px]">close</span>
            </button>
          ) : null}
        </div>
        <div className="text-center">
          <div className="mx-auto flex size-14 items-center justify-center rounded-full border-2 border-white bg-surface-variant text-headline-sm font-bold text-secondary shadow-sm overflow-hidden">
            {showAvatar ? (
              <img
                src={avatarUrl!}
                alt=""
                className="size-full object-cover"
                onError={() => setFailedAvatarUrl(avatarUrl)}
              />
            ) : conversation ? (
              customerName(conversation).slice(0, 1).toUpperCase()
            ) : (
              "?"
            )}
          </div>
          <h4 className="mt-2 text-headline-sm">{conversation ? customerName(conversation) : "Chưa chọn"}</h4>
          <div className="mt-2 inline-flex items-center gap-1 rounded-full border border-amber-200 bg-amber-50 px-2.5 py-0.5">
            <span aria-hidden="true" className="material-symbols-outlined text-[14px] text-amber-500">star</span>
            <span className="text-label-sm font-bold text-amber-800">Ưu tiên chăm sóc</span>
          </div>
        </div>
        <div className="mt-4 space-y-2.5 text-body-md">
          <div className="flex items-center gap-2.5">
            <span aria-hidden="true" className="material-symbols-outlined text-[18px] text-tertiary">hub</span>
            <span>{conversation ? platformLabel(conversation.platform) : "Mọi kênh"}</span>
          </div>
          <div className="flex items-start gap-2.5">
            <span aria-hidden="true" className="material-symbols-outlined text-[18px] text-tertiary">tag</span>
            <span
              className="min-w-0 truncate font-mono text-mono-status"
              title={conversation?.externalThreadId ?? undefined}
            >
              {conversation?.externalThreadId ?? "Chưa có mã"}
            </span>
          </div>
          <div className="flex items-center gap-2.5">
            <span aria-hidden="true" className="material-symbols-outlined text-[18px] text-tertiary">schedule</span>
            <span>{formatRelative(conversation?.lastMessageAt ?? null)}</span>
          </div>
        </div>
      </Card>

      <ContactMemoryPanel
        contactId={conversation?.contactId ?? null}
        onNotify={(message) => onNotify(message)}
      />

      <SaleAssistPanel
        conversationId={conversation?.id ?? null}
        platform={conversation?.platform ?? null}
        onUseDraft={onUseSaleAssistDraft}
        onNotify={onNotify}
      />
    </aside>
  );
}

export default function ConversationsPage() {
  const queryClient = useQueryClient();
  // Deep-link từ notification: /conversations/{id} preselect hội thoại đó.
  const { conversationId: routeConversationId } = useParams<{ conversationId: string }>();
  // Giữ ngữ cảnh khi F5: filter + hội thoại đang xem lưu localStorage, không reset về "Tất cả".
  const [statusFilter, setStatusFilter] = usePersistentState<StatusFilter>("inbox-status-filter", "all");
  const [inboxIdFilter, setInboxIdFilter] = usePersistentState<string>("inbox-channel-filter", "all");
  const [search, setSearch] = useState("");
  const [selectedId, setSelectedId] = usePersistentState<string | null>("inbox-selected-id", null);
  // Deep-link từ notification thắng giá trị đã lưu: init undefined để lần mount đầu có route vẫn override.
  const [syncedRouteId, setSyncedRouteId] = useState<string | undefined>(undefined);
  if (routeConversationId && routeConversationId !== syncedRouteId) {
    setSyncedRouteId(routeConversationId);
    setSelectedId(routeConversationId);
  }
  const [draft, setDraft] = useState("");
  const [notice, setNotice] = useState<PageNotice | null>(null);
  const [retryingMessageIds, setRetryingMessageIds] = useState<ReadonlySet<string>>(() => new Set());
  const [retryErrors, setRetryErrors] = useState<Readonly<Record<string, string>>>({});
  const retryInFlightRef = useRef<ReadonlySet<string>>(new Set());
  const [contextOpen, setContextOpen] = useState(false);
  const [listCollapsed, toggleList] = useCollapsed("inbox-list-collapsed");
  const [contextCollapsed, toggleContext] = useCollapsed("inbox-context-collapsed");
  const gridStyle = {
    "--list-col": listCollapsed ? "64px" : "minmax(260px,320px)",
    "--list-col-wide": listCollapsed ? "64px" : "300px",
    "--context-col": contextCollapsed ? "56px" : "320px",
  } as CSSProperties;
  const [contextForId, setContextForId] = useState(selectedId);
  if (selectedId !== contextForId) {
    setContextForId(selectedId);
    setContextOpen(false);
  }

  useEffect(() => {
    if (!notice) return;
    const timeout = window.setTimeout(() => setNotice(null), 3_800);
    return () => window.clearTimeout(timeout);
  }, [notice]);

  function showNotice(message: string, tone: NoticeTone = "info") {
    setNotice({ message, tone });
  }

  const meQuery = useQuery({ queryKey: ["me"], queryFn: getMe });
  const meId = meQuery.data?.sub ?? null;
  // Vẫn mở kết nối realtime để tin nhắn/hội thoại tự cập nhật; chỉ bỏ pill hiển thị trạng thái kết nối.
  const { typingConversationIds } = useInboxRealtime(Boolean(meQuery.data));

  const channelsQuery = useQuery({
    queryKey: ["inbox", "channels"],
    queryFn: listChannels,
  });

  const backendStatus = statusFilter === "mine" || statusFilter === "all" ? undefined : statusFilter;
  const debouncedSearch = useDebounce(search, 300);
  const conversationsList = useInfiniteList<ConversationListItem, ConversationCursorPage | ConversationListResponse>({
    queryKey: [
      "inbox",
      "conversations",
      {
        status: backendStatus,
        inboxId: inboxIdFilter,
        q: debouncedSearch.trim() || undefined,
        assignedTo: statusFilter === "mine" ? meId : undefined,
      },
    ],
    enabled: statusFilter !== "mine" || Boolean(meId),
    queryFn: async (pageParam) => {
      const cursor = typeof pageParam === "string" ? pageParam : null;
      const page = typeof pageParam === "number" ? pageParam : 1;
      return listConversations({
        status: backendStatus,
        inboxId: inboxIdFilter === "all" ? undefined : inboxIdFilter,
        q: debouncedSearch.trim() || undefined,
        assignedTo: statusFilter === "mine" ? (meId ?? undefined) : undefined,
        cursor,
        page,
        pageSize: 40,
      });
    },
  });

  const countsQuery = useQuery({
    queryKey: [
      ...CONVERSATION_COUNTS_QUERY_KEY,
      {
        inboxId: inboxIdFilter,
        q: debouncedSearch.trim() || undefined,
      },
    ],
    queryFn: () =>
      getConversationCounts({
        inboxId: inboxIdFilter === "all" ? undefined : inboxIdFilter,
        q: debouncedSearch.trim() || undefined,
      }),
    staleTime: 15_000,
  });

  const conversationItems = conversationsList.items;
  const filteredItems = conversationItems;
  const conversationsQuery = conversationsList.query;

  const activeConversationId = selectedId ?? filteredItems[0]?.id ?? null;
  const selectedListItem = filteredItems.find((item) => item.id === activeConversationId);

  const detailQuery = useQuery({
    queryKey: ["inbox", "conversation", activeConversationId],
    queryFn: () => getConversation(activeConversationId ?? ""),
    enabled: Boolean(activeConversationId),
  });

  const invalidateActive = async (includeDetail = true) => {
    await queryClient.invalidateQueries({ queryKey: ["inbox", "conversations"] });
    if (includeDetail) {
      await queryClient.invalidateQueries({ queryKey: ["inbox", "conversation", activeConversationId] });
    }
  };

  const sendMutation = useMutation({
    mutationFn: () => sendConversationMessage(activeConversationId ?? "", draft.trim()),
    onSuccess: async (message) => {
      setDraft("");
      showNotice("Tin nhắn đã được gửi.", "success");
      queryClient.setQueryData<ConversationDetail>(["inbox", "conversation", activeConversationId], (old) => {
        if (!old || old.messages.some((item) => item.id === message.id)) return old;
        // BE tu tat AI khi sale gui tay (handover) - dong bo cache ngay
        return { ...old, lastMessageAt: message.sentAt, messages: [...old.messages, message], aiAutoReplyEnabled: false };
      });
      await invalidateActive(false);
    },
  });

  const aiToggleMutation = useMutation({
    mutationFn: (enabled: boolean) => setConversationAi(activeConversationId ?? "", enabled),
    onSuccess: (_, enabled) => {
      showNotice(enabled ? "Đã bật AI trả lời tự động cho hội thoại này." : "Đã tắt AI — sale phụ trách hội thoại.", "success");
      void invalidateActive();
    },
  });

  // Review-gate P3: duyệt/từ chối AI draft đang hold (status pending_approval)
  const approveDraftMutation = useMutation({
    mutationFn: (messageId: string) => approveConversationDraft(activeConversationId ?? "", messageId),
    onSuccess: () => {
      showNotice("Đã duyệt — tin nhắn được gửi tới khách.", "success");
      void invalidateActive();
    },
    onError: (error) => {
      showNotice(errorMessage(error), "error");
      void invalidateActive();
    },
  });
  const rejectDraftMutation = useMutation({
    mutationFn: (messageId: string) => rejectConversationDraft(activeConversationId ?? "", messageId),
    onSuccess: () => {
      showNotice("Đã bỏ bản nháp AI — tin không được gửi.", "info");
      void invalidateActive();
    },
    onError: (error) => showNotice(errorMessage(error), "error"),
  });

  // Nút "Tạo lại phản hồi AI" trên tin bị chặn: AI soạn lại cho tin khách đang chờ.
  const regenerateMutation = useMutation({
    mutationFn: () => regenerateAiReply(activeConversationId ?? ""),
    onSuccess: () => {
      showNotice("AI đang soạn lại phản hồi — tin mới sẽ hiện trong hội thoại.", "info");
      void invalidateActive();
    },
    onError: (error) => showNotice(errorMessage(error), "error"),
  });

  const retryMutation = useMutation({
    mutationFn: ({ conversationId, messageId }: { conversationId: string; messageId: string }) =>
      retryConversationMessage(conversationId, messageId),
    retry: false,
    onMutate: ({ messageId }) => {
      setRetryingMessageIds((current) => new Set([...current, messageId]));
      setRetryErrors((current) => {
        const next = { ...current };
        delete next[messageId];
        return next;
      });
    },
    onSuccess: (message, { conversationId, messageId }) => {
      setRetryErrors((current) => {
        const next = { ...current };
        delete next[messageId];
        return next;
      });
      queryClient.setQueryData<ConversationDetail>(["inbox", "conversation", conversationId], (old) => {
        if (!old) return old;
        return {
          ...old,
          messages: old.messages.map((item) => (item.id === message.id ? message : item)),
        };
      });
      showNotice("Đã gửi lại tin nhắn tới khách.", "success");
      void queryClient.invalidateQueries({
        queryKey: ["inbox", "conversation", conversationId],
        exact: true,
      });
    },
    onError: (error, { conversationId, messageId }) => {
      const message = errorMessage(error);
      setRetryErrors((current) => ({ ...current, [messageId]: message }));
      showNotice(message, "error");
      void queryClient.invalidateQueries({
        queryKey: ["inbox", "conversation", conversationId],
        exact: true,
      });
    },
    onSettled: (_data, _error, { conversationId, messageId }) => {
      const retryKey = `${conversationId}:${messageId}`;
      retryInFlightRef.current = new Set(
        [...retryInFlightRef.current].filter((key) => key !== retryKey),
      );
      setRetryingMessageIds((current) => {
        const next = new Set(current);
        next.delete(messageId);
        return next;
      });
    },
  });

  const actionError = sendMutation.error;

  const selectedConversation = detailQuery.data;
  const countLabel = (value: number | undefined): string => {
    if (countsQuery.isLoading) return "…";
    if (countsQuery.isError) return "—";
    return String(value ?? 0);
  };
  const openCount = countLabel(countsQuery.data?.open);

  return (
    <AppShell title="Hội thoại đa kênh" noPadding>
      {/* Laptop: 2 cột (list+chat), panel khách = drawer. Màn ≥2xl: 3 cột cố định. */}
      <div className="flex h-full min-h-0 flex-col overflow-y-auto p-2 sm:p-3 lg:overflow-hidden">
      {notice ? (
        <div className="fixed right-4 top-20 z-[90] w-[min(360px,calc(100vw-32px))]">
          <Alert tone={notice.tone}>{notice.message}</Alert>
        </div>
      ) : null}

      {/* Header compact: 1 hàng, số liệu inline — nhường chiều cao cho list/chat. */}
      <div className="mb-2 flex shrink-0 flex-wrap items-center justify-between gap-x-4 gap-y-1.5 rounded-lg border border-outline bg-surface-container-lowest px-3 py-2">
        <div className="min-w-0">
          <h1 className="text-headline-sm leading-tight">Hộp thư tập trung</h1>
        </div>
        <div className="flex flex-wrap items-center gap-x-4 gap-y-1 text-label-sm">
          <span className="inline-flex items-baseline gap-1">
            <span className="text-body-md font-bold leading-none text-primary">{openCount}</span>
            <span className="text-on-surface-variant">Đang mở</span>
          </span>
          <StatusPill
            tone={conversationsQuery.isError || countsQuery.isError ? "error" : "success"}
          >
            {conversationsQuery.isError
              ? "Mất kết nối"
              : countsQuery.isError
                ? "Không tải được số liệu"
                : conversationsQuery.isLoading
                  ? "Đang tải..."
                  : `${conversationsList.total ?? "—"} hội thoại`}
          </StatusPill>
        </div>
      </div>

      {actionError ? (
        <div className="mb-2 shrink-0 rounded-lg border border-error/30 bg-error/10 px-3 py-2 text-body-md text-error">
          {errorMessage(actionError)}
        </div>
      ) : null}

      {/* lg–xl: list | chat. 2xl+: list | chat | context. */}
      <div
        style={gridStyle}
        className="grid grid-cols-1 gap-2 lg:min-h-0 lg:flex-1 lg:grid-cols-[var(--list-col)_minmax(0,1fr)] 2xl:grid-cols-[var(--list-col-wide)_minmax(0,1fr)_var(--context-col)]"
      >
        {listCollapsed ? (
        <aside className="hidden min-w-0 flex-col items-center overflow-hidden rounded-lg border border-outline bg-surface-container-lowest lg:flex lg:h-full lg:min-h-0">
          <div className="flex w-full flex-1 flex-col items-center gap-1.5 overflow-y-auto py-2">
            {filteredItems.map((conversation) => {
              const name = customerName(conversation);
              const selected = conversation.id === activeConversationId;
              return (
                <button
                  key={conversation.id}
                  type="button"
                  onClick={() => setSelectedId(conversation.id)}
                  title={name}
                  aria-label={name}
                  className={[
                    "relative flex size-10 shrink-0 items-center justify-center overflow-hidden rounded-lg text-[11px] font-bold transition-colors",
                    selected
                      ? "bg-primary/10 text-primary ring-1 ring-primary/30"
                      : "bg-surface-container text-secondary hover:bg-surface-container-high",
                  ].join(" ")}
                >
                  {conversation.contactAvatarUrl ? (
                    <img
                      src={conversation.contactAvatarUrl}
                      alt=""
                      className="size-full object-cover"
                      onError={(e) => { (e.target as HTMLImageElement).style.display = "none"; }}
                    />
                  ) : (
                    name.slice(0, 2).toUpperCase()
                  )}
                  {conversation.unreadCount > 0 ? (
                    <span className="absolute right-0.5 top-0.5 size-2 rounded-full bg-primary" />
                  ) : null}
                </button>
              );
            })}
          </div>
          <div className="flex w-full justify-center border-t border-outline py-1.5">
            <PanelToggle
              collapsed
              onToggle={toggleList}
              label="Hiện danh sách hội thoại"
              className="text-secondary hover:bg-surface-container-low"
            />
          </div>
        </aside>
        ) : null}
        <aside
          className={[
            "min-h-[380px] min-w-0 flex-col overflow-hidden rounded-lg border border-outline bg-surface-container-lowest lg:h-full lg:min-h-0",
            listCollapsed ? "flex lg:hidden" : "flex",
          ].join(" ")}
        >
          <div className="shrink-0 border-b border-outline px-3 py-2.5">
            <h2 className="mb-2 text-body-md font-bold text-on-surface">Danh sách hội thoại</h2>
            <Input
              icon="search"
              value={search}
              onChange={(event) => setSearch(event.target.value)}
              placeholder="Tìm tên, SĐT, mã hội thoại..."
            />
            {/* Status + kênh: luôn 1 hàng cuộn ngang, không wrap ăn chiều cao list. */}
            <div className="mt-2 flex gap-1.5 overflow-x-auto pb-0.5 [scrollbar-width:thin]">
              {STATUS_FILTERS.map((item) => (
                <FilterChip
                  key={item.value}
                  active={statusFilter === item.value}
                  icon={item.icon}
                  label={item.label}
                  onClick={() => {
                    setStatusFilter(item.value);
                    setSelectedId(null);
                  }}
                />
              ))}
            </div>
            <div className="mt-1.5 flex gap-1.5 overflow-x-auto pb-0.5 [scrollbar-width:thin]">
              <FilterChip
                active={inboxIdFilter === "all"}
                label="Tất cả kênh"
                onClick={() => {
                  setInboxIdFilter("all");
                  setSelectedId(null);
                }}
              />
              {channelsQuery.data?.map((channel) => (
                <FilterChip
                  key={channel.id}
                  active={inboxIdFilter === channel.id}
                  label={channel.name}
                  onClick={() => {
                    setInboxIdFilter(channel.id);
                    setSelectedId(null);
                  }}
                />
              ))}
            </div>
          </div>

          <div className="flex-1 overflow-y-auto">
            {conversationsList.isLoading ? (
              <p className="p-3 text-body-md text-on-surface-variant">Đang tải danh sách hội thoại...</p>
            ) : conversationsList.isError ? (
              <p className="p-3 text-body-md text-error">{errorMessage(conversationsList.error)}</p>
            ) : filteredItems.length === 0 ? (
              <p className="p-3 text-body-md text-on-surface-variant">Không có hội thoại khớp bộ lọc.</p>
            ) : (
              <>
                {filteredItems.map((conversation) => (
                  <ConversationRow
                    key={conversation.id}
                    conversation={conversation}
                    selected={conversation.id === activeConversationId}
                    onSelect={() => setSelectedId(conversation.id)}
                  />
                ))}
                <InfiniteScrollSentinel
                  hasNextPage={conversationsList.hasNextPage}
                  isFetchingNextPage={conversationsList.isFetchingNextPage}
                  onLoadMore={conversationsList.fetchNextPage}
                />
              </>
            )}
          </div>
          <div className="hidden shrink-0 justify-end border-t border-outline px-2 py-1.5 lg:flex">
            <PanelToggle
              collapsed={false}
              onToggle={toggleList}
              label="Ẩn danh sách hội thoại"
              className="text-secondary hover:bg-surface-container-low"
            />
          </div>
        </aside>

        <ChatPanel
          conversation={selectedConversation}
          isLoading={detailQuery.isLoading || (Boolean(activeConversationId) && !selectedListItem && conversationsQuery.isFetching)}
          error={detailQuery.error}
          isAiTyping={Boolean(activeConversationId && typingConversationIds.has(activeConversationId))}
          draft={draft}
          onDraftChange={setDraft}
          sending={sendMutation.isPending}
          onSubmit={() => {
            if (!activeConversationId || !draft.trim() || sendMutation.isPending) return;
            sendMutation.mutate();
          }}
          aiToggling={aiToggleMutation.isPending}
          onToggleAi={(enabled) => {
            if (!activeConversationId || aiToggleMutation.isPending) return;
            aiToggleMutation.mutate(enabled);
          }}
          draftActionBusy={approveDraftMutation.isPending || rejectDraftMutation.isPending}
          onApproveDraft={(messageId) => {
            if (!activeConversationId || approveDraftMutation.isPending) return;
            approveDraftMutation.mutate(messageId);
          }}
          onRejectDraft={(messageId) => {
            if (!activeConversationId || rejectDraftMutation.isPending) return;
            rejectDraftMutation.mutate(messageId);
          }}
          onRetryMessage={(messageId) => {
            if (!activeConversationId) return;
            const retryKey = `${activeConversationId}:${messageId}`;
            if (retryInFlightRef.current.has(retryKey)) return;
            retryInFlightRef.current = new Set([...retryInFlightRef.current, retryKey]);
            retryMutation.mutate({ conversationId: activeConversationId, messageId });
          }}
          retryingMessageIds={retryingMessageIds}
          retryErrors={retryErrors}
          onRegenerateReply={() => {
            if (!activeConversationId || regenerateMutation.isPending) return;
            regenerateMutation.mutate();
          }}
          regenerating={regenerateMutation.isPending}
          contextOpen={contextOpen}
          onOpenContext={() => setContextOpen((open) => !open)}
        />

        {/* Desktop rộng: cột context cố định */}
        <div className="hidden min-h-0 2xl:block">
          {contextCollapsed ? (
            <aside className="flex h-full flex-col items-center gap-2 rounded-lg border border-outline bg-surface-container-lowest py-2">
              <PanelToggle
                collapsed
                onToggle={toggleContext}
                side="right"
                label="Hiện thông tin khách hàng"
                className="text-secondary hover:bg-surface-container-low"
              />
              <button
                type="button"
                onClick={toggleContext}
                title="Thông tin khách hàng"
                aria-label="Thông tin khách hàng"
                className="inline-flex size-9 items-center justify-center rounded-lg text-secondary hover:bg-surface-container-low"
              >
                <span aria-hidden="true" className="material-symbols-outlined text-[20px]">person</span>
              </button>
            </aside>
          ) : (
            <ContextPanel
              conversation={selectedConversation}
              onCollapse={toggleContext}
              onUseSaleAssistDraft={(value) => setDraft(value)}
              onNotify={showNotice}
            />
          )}
        </div>
      </div>

      {/* Laptop/tablet: drawer panel khách — không chiếm ngang 3 cột */}
      {contextOpen ? (
        <div className="fixed inset-0 z-[80] 2xl:hidden" role="dialog" aria-modal="true" aria-label="Thông tin khách hàng">
          <button
            type="button"
            className="absolute inset-0 bg-black/35"
            aria-label="Đóng"
            onClick={() => setContextOpen(false)}
          />
          <div className="absolute inset-y-0 right-0 flex w-[min(100vw-2rem,360px)] flex-col border-l border-outline bg-surface p-3 shadow-2xl">
            <ContextPanel
              conversation={selectedConversation}
              onClose={() => setContextOpen(false)}
              onUseSaleAssistDraft={(value) => {
                setDraft(value);
                setContextOpen(false);
              }}
              onNotify={showNotice}
            />
          </div>
        </div>
      ) : null}
      </div>
    </AppShell>
  );
}

