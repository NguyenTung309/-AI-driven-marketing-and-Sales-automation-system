# SPEC-05 — Lead & CRM

Status: `DRAFT`
Traces to: FR-05, UC-D01..D10, UC-F01..F08, UC-G01..G08, SW-057..068

## Update 2026-11-05 — Independent Lead worker

Thiết kế áp dụng cho lần cập nhật tiếp theo: [SPEC-19](../19-independent-lead-scoring/SPEC.md), [PLAN-19](../19-independent-lead-scoring/PLAN.md). Trạng thái **PLANNED / NOT IMPLEMENTED**; chỉ provision tám trọng số lên production đã được xác minh riêng trong [EVIDENCE](../19-independent-lead-scoring/EVIDENCE.md).

- Giữ tám trọng số và cumulative scoring hiện có, `cold <30`, `warm 30..69`, `hot >=70`.
- Trigger là tin khách mới đã lưu, độc lập với Chat Agent và AI toggle hội thoại; chỉ từ activation, không backfill hoặc rescore lịch sử.
- Giữ Sale scope theo inbox/page và owner hiện có; không tự phân phối lead Nóng sang Sale khác toàn tenant.
- Các ý tưởng cũ bên dưới về re-evaluate mỗi activity, DB trigger, tự reassign và mở rộng drip là roadmap lịch sử của draft, **không được dùng để mở rộng SPEC-19**. Phase này giữ lifecycle hiện hữu và kiểm tra outbound side effects trước rollout.

## 1. Business Context

5-channel lead routing với weighted scoring. Phân loại Nóng ≥70 / Ấm 30–69 / Lạnh <30. Drip + nurture + remarketing.

## 2. User Stories

- AS A PM I WANT scoring rules editable per channel SO THAT I can rebalance weights when channel quality shifts.
- AS A Sale I WANT hot leads pushed to me <2 min SO THAT I close while warm.

## 3. Acceptance Criteria (EARS)

- THE SYSTEM SHALL compute lead score from `lead_scoring_rules` weighted by `(platform, event_code)`.
- WHEN `leads.score >= 70` THE SYSTEM SHALL `assign` to an active sale + Telegram alert within 2 minutes.
- THE SYSTEM SHALL classify stage: `score >= 70 = hot`, `30..69 = warm`, `<30 = cold`.
- WHEN a lead with `score >= 70` has no `lead_activities` in 24h THE SYSTEM SHALL reassign to another sale.
- WHILE `stage = 'cold'` THE SYSTEM SHALL execute drip sequence per platform (Zalo 7-day, FB 5-day).
- WHEN a lead becomes `customer` THE SYSTEM SHALL trigger welcome sequence + onboarding kit (FR-07).

## 4. API Contracts / Data Models

- `GET /api/leads?stage=&platform=` — list
- `POST /api/leads/{id}/assign` — assign sale
- `GET /api/leads/scoring-rules`, `PUT /api/leads/scoring-rules/{id}`
- Tables: `leads`, `lead_scoring_rules`, `lead_activities`, `contacts`.

## 5. Technical Constraints

- Scoring re-evaluated on every `lead_activities` insert via DB trigger or app handler.
- Drip jobs in MassTransit with delayed messages.

## 6. Out of Scope

- Phone-call CTI integration.

## 7. NFR

NFR-01 (assign p95 <2s), NFR-04 (≥500 leads/min scoring).

## 8. Error Handling Matrix

| Error | Detection | User-visible | Recovery |
|---|---|---|---|
| Sale offline | absence in last 15 min | round-robin to next | auto |
| Telegram failure | bot lib exception | banner | email fallback |

## 9. Open Questions

| Item | Owner | Due | Status |
|---|---|---|---|
| Assignment trong phase tách worker | Người dùng | 2026-11-05 | Chốt tại SPEC-19: giữ Sale phụ trách page/hội thoại, không tự chuyển khi điểm tăng; không triển khai round-robin/skill-based trong phase này. |
