---
skill: lead-scoring
agents: [Agent-Lead]
owner: PM + Sales
updated: 2026-11-05
---

# Skill — Lead Scoring

## Stage thresholds

| Stage | Score range |
|---|---|
| hot | ≥ 70 |
| warm | 30–69 |
| cold | < 30 |

## Default rules (seed `lead_scoring_rules`)

Nguồn trọng số: `LeadScoringDefaults.Rules`. Tám rule generic đã provision cho tenant production `default`; [evidence](../specs/19-independent-lead-scoring/EVIDENCE.md). Việc tách worker trong [SPEC-19](../specs/19-independent-lead-scoring/SPEC.md) vẫn **PLANNED**, chưa phải runtime hiện tại.

| Event code | Platform | Weight |
|---|---|---|
| `asked_substantive_question` | any | +8 |
| `asked_class_size` | any | +12 |
| `asked_schedule` | any | +10 |
| `asked_teacher` | any | +10 |
| `asked_commitment` | any | +15 |
| `asked_price` | any | +9 |
| `purchase_intent` | any | +20 |
| `fast_reply` | any | +5 |

Mỗi mã tính một lần trong một tin; các tin mới khác nhau tiếp tục cộng theo guard timestamp hiện hữu. Fast reply là tối đa 5 phút sau outbound trước đó, gồm tin Sale/AI; riêng tín hiệu này hiện có thể tạo lead. Không thêm `sends_dm`, cap100 hoặc cửa sổ dedup 30 ngày.

## SLA per stage

- **hot**: assigned within 2 min, sale reply within 5 min.
- **warm**: drip sequence by platform; check-in every 48h.
- **cold**: remarketing weekly, value content monthly.

## Guarantees

- Mọi điểm thay đổi đều append `lead_activities` (audit).
- Thiết kế SPEC-19: tự chấm theo tin khách mới sau activation, kể cả Chat off; không chấm theo mỗi activity hoặc recompute lịch sử.
- Không hardcode weight trong code — đọc từ DB.
- Giữ Sale scope theo inbox/page và owner; không tự phân phối lại khi điểm tăng. SLA/drip bên trên là mục tiêu vận hành cũ, không phải yêu cầu bật thêm automation của phase tách worker.
