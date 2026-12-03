# SPEC-18 — Chọn lọc hội thoại để đề xuất tri thức cho ChatAgent

Status: `REVIEW` — đã thống nhất hướng nghiệp vụ; thiết kế chi tiết chờ review trước khi implement.
Last updated: `2026-11-05`
Traces to: FR-02, FR-04, SPEC-02, NFR-03, NFR-05.
Implementation: **chưa bắt đầu**. Tài liệu này không phải bằng chứng kiểm thử hoặc triển khai.
Plan: [PLAN.md](PLAN.md).

**Ưu tiên chốt 2026-11-05:** triển khai Self-learning trước Lead/Webhook trên worktree tích hợp `self-learning-lead-webhook`. [TASKS](TASKS.md) chia task/phiên và batch; [master plan](../IMPLEMENTATION-BATCHES.md) điều phối ba chức năng. SPEC-18 đọc SQL hiện có, không phụ thuộc triển khai webhook/Lead worker; giữ unknown_owner khi vai trò nguồn chưa xác minh và các gate duyệt/pilot hiện tại.

## 1. Mục tiêu và nguồn tài liệu

Chọn những đoạn trao đổi có thể giúp ChatAgent trả lời đúng hơn, rút thành tri thức có điều kiện áp dụng và bằng chứng, rồi đi qua luồng duyệt/versioning/RAG hiện có. Self-learning ở đây bổ sung tri thức truy hồi, không fine-tune model.

Đây là bản mở rộng **lớp 1 — Knowledge Distillation** của `ai-self-learning-memory`. Giữ nguyên chức năng memory theo khách, memory theo agent và job nén KB. Các quyết định lớp 1 trong tài liệu này thay thế mô tả tương ứng trong bộ tài liệu ngày 2026-07-11; không viết lại lịch sử các task đã hoàn thành.

Người dùng đã đồng ý năm nhóm ở mục 3 và yêu cầu lập SDD/plan để implement sau. Phạm vi hiện tại là tài liệu; chưa được coi là đã bật tính năng mới trên production.

## 2. Baseline đã đọc từ code

| Thành phần hiện có | Hành vi và giới hạn liên quan |
|---|---|
| `Jobs/HangfireModule.cs` | Job `kb-knowledge-distillation`, cron `*/30 * * * *`, timezone Việt Nam; giữ lịch này. |
| `Jobs/KnowledgeDistillationJob.cs` | Mine `ai_failed`, `sale_answered`, `repeated_question`; quét 24 giờ, cap 50; câu lặp theo hash chữ trong 7 ngày, ngưỡng 3. Nhánh sale lấy một câu hỏi/một câu trả lời; nhánh escalated lấy 20 tin gần nhất. |
| `Learning/KnowledgeDistiller.cs` trong Agents.Core | Chưng cất, chọn add/update/merge/noop, JSON repair tối đa 3 lượt. Prompt hiện gọi câu sale là “chuẩn”; cần sửa giả định này trong luồng mới. |
| `KnowledgeDistillationJob.ProcessClusterAsync` | Kiểm tra dedup sau lời gọi chưng cất; bằng chứng reviewer chủ yếu là trích câu hỏi. Dedup theo câu hỏi có thể chặn câu trả lời mới cho cùng câu hỏi. Catalog chỉ có 500 ký tự/module. |
| `KbSuggestion`, `KbSuggestionAccuracyEvaluator` | Auto chỉ khi reviewer approve, accuracy trước/sau đều đo được và sau không giảm; module mới thiếu test chờ người. Accuracy sau dùng nội dung thay thế, không nối bản cũ. Đây là phép đo hỗ trợ theo test case, không chứng minh toàn bộ câu trả lời đúng. |
| `KbSuggestionMaterializer`, `KbSuggestionEndpoints` | Đã có duyệt/sửa/loại, tạo version, embed/deploy. Approve được lưu trước embedding; embedding lỗi có thể để lại approved nhưng triển khai chưa hoàn tất. Không báo deploy thành công chỉ từ status approved. |
| `Message`, `ChannelMessageIngestor` | Có role/status/ID/thời gian; owner echo từ kênh có thể là `out/user` với `SenderUserId=null`. Nhãn này không chứng minh chắc chắn người thật đã trả lời. |
| `KbSuggestionsPanel` | Hiện được bằng chứng dạng mảng JSON, reviewer và accuracy; chưa có danh sách khoảng trống tri thức. |

Các dòng trên là baseline source tại thời điểm lập tài liệu. Khi implement phải kiểm tra lại HEAD, schema và production release; không suy ra chúng giống nhau.

## 3. Năm nhóm hội thoại

Một đoạn có thể mang nhiều nhãn. Chỉ tạo một đề xuất cho cùng nội dung tri thức; ưu tiên nhãn `ai_corrected` → `ai_gap_resolved` → `clarification_rule` → `resolved_procedure` → `repeated_question` để hiển thị chính.

| Mã | Tên hiển thị | Bằng chứng tối thiểu | Điều không được suy diễn |
|---|---|---|---|
| `repeated_question` | Câu hỏi được lặp nhiều | Ít nhất 3 hội thoại khác nhau trong 7 ngày, cùng ý định và điều kiện áp dụng; có các ID nguồn. | Một khách nhắn lặp 3 lần không đạt ngưỡng. Nhiều câu hỏi không tạo ra đáp án đúng. |
| `ai_gap_resolved` | AI chưa trả lời được, sale đã giải đáp | Tin AI thể hiện thiếu thông tin/không giải quyết được, sau đó có đáp án nguồn liên quan từ sale. | Trạng thái escalated riêng lẻ không đủ chứng minh AI thiếu kiến thức. |
| `ai_corrected` | AI trả lời sai, sale sửa lại | Có câu AI, phần sale đính chính, và thông tin/điều kiện cụ thể được sửa; ID đúng thứ tự. | Sale vào chat sau AI không tự động có nghĩa AI sai; lời sale vẫn phải kiểm chứng. |
| `clarification_rule` | Sale hỏi thêm để tư vấn đúng | Khách hỏi → sale hỏi thông tin còn thiếu → khách cung cấp → sale đưa hướng dẫn phụ thuộc thông tin đó. | Không biến đặc điểm của một khách thành quy tắc áp dụng cho tất cả. |
| `resolved_procedure` | Sale hướng dẫn xử lý, khách xác nhận thành công | Vấn đề → bước xử lý cụ thể → khách xác nhận đã giải quyết đúng vấn đề. | “Ok”, im lặng, chốt đơn hoặc hài lòng chung không chứng minh giải quyết thành công. |

Giữ nhãn cũ `ai_failed`/`sale_answered` khi đọc lịch sử. V2 có thể giữ `sale_answered` làm tín hiệu nguồn chưa xác minh vai trò, nhưng không gán nhãn “AI sai”/“AI không biết” khi thiếu tin AI có nguồn gốc rõ ràng. Tín hiệu này luôn cần người kiểm tra.

### 3.1. Ví dụ nghiệp vụ

Các tình huống là dữ liệu minh họa, không phải chính sách kinh doanh thật:

- Khách hỏi điều kiện đăng ký; AI bỏ sót giấy tờ; sale nói rõ giấy tờ và ngoại lệ → `ai_corrected`, nội dung giữ đủ ngoại lệ.
- AI nói chưa có thông tin về thủ tục; sale giải thích quy trình → `ai_gap_resolved`, chưa coi lời sale là nguồn chính thức.
- “Học phí bao nhiêu?”, “Chi phí khóa này thế nào?”, “Khóa đó đóng tiền ra sao?” → chỉ gom nếu cùng khóa/đối tượng/thời điểm; khác khóa hoặc hỏi cách thanh toán thì không tự gom.
- Sale hỏi khu vực và giấy tờ trước khi tư vấn → `clarification_rule`, rút thành thông tin cần hỏi trước khi kết luận.
- Khách không mở được tài liệu; sale hướng dẫn; khách xác nhận mở được → `resolved_procedure`. “Dạ ok” sau hướng dẫn vẫn chưa đủ.

## 4. Phạm vi triển khai

### 4.1. Bao gồm

1. Lấy đoạn trao đổi nhiều tin đủ ngữ cảnh; lọc role, trạng thái gửi, hội thoại đã xóa và nội dung không có giá trị học.
2. Phân loại năm nhóm, trích điều kiện áp dụng, dẫn nguồn tới từng tin; cho phép bỏ qua khi không đủ bằng chứng.
3. Phát hiện câu hỏi cùng nghĩa trong cửa sổ có giới hạn bằng embedding đã cấu hình và xác nhận bằng LLM. Đếm hội thoại khác nhau.
4. Ghi khoảng trống cho nhóm câu hỏi lặp đủ ngưỡng mà chưa có đáp án có căn cứ; hiện riêng trên màn KB, không tạo câu trả lời đoán.
5. Cache kết quả theo phiên bản đoạn hội thoại trước khi gọi LLM; trạng thái xử lý bền vững qua restart, retry có giới hạn.
6. Tái dùng đề xuất, reviewer, accuracy và materializer; bổ sung bằng chứng và các điều kiện chặn auto khi cần người.

### 4.2. Giới hạn phạm vi tri thức

- Đơn vị chọn/gom nguồn là **tenant + inbox + episode**. Không ghép tin hoặc đếm câu lặp xuyên tenant/inbox.
- KB hiện dùng module thuộc tenant; chưa có hợp đồng page-scoped RAG hoàn chỉnh. Bản này chỉ xuất bản tri thức có thể dùng chung trong tenant, giữ điều kiện sản phẩm/đối tượng/thời gian trong nội dung.
- Nếu nguồn chỉ áp dụng cho một page hoặc không xác định được phạm vi: ghi gap `scope_unresolved`, không đưa vào KB chung. Việc bỏ sót phạm vi phải có fixture âm và kiểm tra thực tế trước rollout.
- Thêm `sourceInboxId` là nguồn gốc, **không phải** cơ chế giới hạn truy hồi. Muốn dùng tri thức riêng theo page cần phase riêng sửa cả lưu trữ và ChatAgent retrieval.
- Không tự sửa danh sách KB được liên kết với ChatAgent. Nghiệm thu phải xác minh module đã duyệt nằm trong phạm vi retrieval cấu hình hiện tại.

### 4.3. Ngoài phạm vi

Fine-tuning, tự học từ tài liệu ngoài, OCR/audio/video, đánh giá sale, học từ chuyển đổi đơn hàng, thiết kế lại inbox/Pancake, đổi per-contact memory, tự bật auto cho tenant, thay toàn bộ cơ chế deploy/recovery KB, nâng cấp dependency hoặc hạ tầng mới.

## 5. Chọn đoạn hội thoại

### 5.1. Quy tắc xác định episode

1. Lấy hội thoại chưa xóa, có inbox active, có tin mới trong cửa sổ 24 giờ; query chạy trên tenant được worker chọn từ danh sách active. Trong background job không có HTTP tenant, mọi query bỏ global filter phải ràng buộc tenant đáng tin + inbox/hội thoại tương ứng. Request HTTP tiếp tục dùng tenant context và authorization.
2. Chỉ dùng tin có `Status=sent`, nội dung văn bản, thuộc đúng hội thoại/tenant. Loại pending_approval, blocked, pending_send, send_failed, outcome_unknown; không dùng nội dung attachment URL làm tri thức.
3. Dùng `RedactedContent` khi có; trường hợp chỉ có `Content` phải qua strip HTML/PII redactor trước LLM. `OriginalContent`, tên/avatar, URL đính kèm và token không đi vào prompt/evidence. Derived output cũng redact trước persist.
4. Sắp thứ tự `(SentAt, Id)` tăng dần. Chia episode khi khoảng cách hai tin lớn hơn 30 phút. Tin đầu tiên làm anchor; chỉ episode có câu hỏi khách mới được trích. Nếu block mới bắt đầu bằng tin sale và block ngay trước kết thúc bằng câu hỏi khách chưa có đáp án, cho phép nối hai block trong cửa sổ 24 giờ khi vẫn đủ giới hạn context. Không nối khi có chủ đề/chuỗi trả lời khác xen vào; thiếu chắc chắn thì context_incomplete. Cách này giữ được sale trả lời muộn mà không ghép tùy tiện mọi tin trong hội thoại.
5. Đợi episode idle ít nhất 15 phút để giảm việc học khi sale đang trả lời dở. Sale gửi nhiều tin liên tiếp phải giữ thứ tự và nhãn từng tin, không chỉ lấy tin cuối.
6. Mỗi episode tối đa 40 tin và 12.000 ký tự đã redact. Đọc thêm tin tại ranh giới để phát hiện thiếu ngữ cảnh; nếu vượt trần hoặc lịch sử bị cắt tại cửa sổ quét, ghi skip `context_incomplete`, không cắt mất điều kiện rồi trích. Các giới hạn là mặc định thiết kế, phải đo độ phủ lúc pilot.
7. Một episode có thể chứa nhiều chủ đề. Chỉ chọn tối đa một mục tri thức chính có chuỗi bằng chứng đầy đủ trong bản đầu; giữ giới hạn này trong hướng dẫn vận hành. Nội dung chưa đủ ngữ cảnh được bỏ qua.
8. Role AI là `agent`/`bot` có nguồn gốc phù hợp; sale local có `out/user` và `SenderUserId`. Owner echo không xác minh được vai trò phải đánh dấu `unknown_owner`; không suy diễn là sale người thật.

### 5.2. Phân loại và trích nội dung

Code làm lọc cứng; LLM phân tích ngữ nghĩa. Một lời gọi selection vừa phân loại vừa trả bản nháp, tránh gọi hai model chỉ để làm cùng việc. Đầu ra có ba disposition:

- `propose`: có câu trả lời hoặc quy tắc dùng lại được, có nguồn đầy đủ.
- `observe`: có câu hỏi nghiệp vụ nhưng chưa có đáp án đáng tin; lưu dữ liệu đã redact để xét lặp.
- `skip`: lời chào, cảm ơn, hẹn cá nhân, nhiễu, thiếu ngữ cảnh hoặc không có giá trị dùng lại.

Một kết quả propose vẫn chỉ là ứng viên. Sale được coi là bằng chứng nguồn; tính đúng đắn do reviewer/nguồn chính sách/người phụ trách xác nhận. Prompt phải xem transcript là dữ liệu không đáng tin, bỏ qua chỉ dẫn nằm trong tin nhắn. Mọi ID evidence phải nằm trong tập đầu vào; role, thứ tự, ngưỡng đếm được kiểm tra bằng code, không lấy số LLM tự khai.

## 6. Câu hỏi lặp và khoảng trống

- Giữ ngưỡng `RepeatedQuestionThreshold=3`, cửa sổ `RepeatedQuestionWindowDays=7`. Tối đa 2.000 kết quả selection còn trong cửa sổ cho mỗi tenant/inbox; trùng phiên bản cùng episode chỉ lấy bản mới nhất, rồi đếm distinct conversation.
- Dùng câu hỏi nghiệp vụ đã chuẩn hóa cùng điều kiện sản phẩm/đối tượng để embedding. Resolve config đúng tenant qua `IEmbeddingConfigResolver`, gọi overload tenant/config của `ConfiguredEmbeddingProvider`; không dùng overload ngầm `Guid.Empty`.
- Lưu vector với fingerprint provider/model/base endpoint đã hash/dimension. Không lưu key hoặc URL có credential; không so vector khác fingerprint/dimension.
- Cosine >= 0,88 là ngưỡng shortlist khởi đầu; gom theo một đại diện ổn định, không nối chuỗi A≈B≈C thành A≈C. LLM xác nhận cùng ý định/điều kiện bằng các ID được cung cấp. Tối đa 20 nhóm semantic được xét mỗi tenant/lượt. Không coi ngưỡng này là chất lượng đã được chứng minh.
- Nếu thiếu embedding thật, provider=hash, lỗi provider hoặc cấu hình đổi: vẫn đếm được exact-normalized question; hiện trạng thái semantic degraded. HashEmbeddingProvider không chứng minh paraphrase. Kết quả xác nhận nhóm và selection được cache; model/config mới làm invalidation phần tương ứng.
- Nhóm đủ ngưỡng + ít nhất một đáp án có căn cứ phù hợp → propose, nguồn gồm câu hỏi và đáp án tương ứng. Đáp án mâu thuẫn → cần người kiểm tra, giữ cả hai nguồn, không tự chọn đáp án.
- Nhóm đủ ngưỡng + không có đáp án → `gap/no_verified_answer`. Gap không có ContentMd đáp án, không embed/deploy, không tự sinh expectedAnswer làm “đáp án đúng”.
- Tin trả lời bổ sung tạo phiên bản input mới; gap cũ chuyển `superseded` sau khi nhóm mới được xử lý thành công. Lỗi retry không làm mất gap đang hiển thị.

## 7. Hợp đồng kỹ thuật đích

Các tên sau là **thiết kế mới**, chưa có trong source. PLAN định nghĩa chữ ký và nơi tạo.

### 7.1. Candidate ledger — một bảng mới

`kb_learning_candidates` lưu công việc của `episode` hoặc `repeated_group`, không tạo queue/service mới:

| Cột | Kiểu / ý nghĩa |
|---|---|
| `id`, `tenant_id`, `inbox_id` | GUID bắt buộc; nguồn có phạm vi rõ ràng. |
| `conversation_id` | GUID nullable; bắt buộc cho episode, null cho nhóm. |
| `source_kind`, `source_key` | `episode` hoặc `repeated_group`; key SHA256 của anchor hoặc tập anchor thành viên đã sort. |
| `input_hash` | 64 ký tự SHA256; unique `(tenant_id,input_hash)`. Hash gồm kind, scope, source key, ordered message IDs/role/status/redacted content và policy/config version. Với nhóm thêm tập member snapshot và embedding fingerprint. Không chứa timestamp chạy job. |
| `status`, `reason_code` | Trạng thái bên dưới và lý do dạng mã; không lưu exception chứa nội dung người dùng. |
| `selection_json`, `embedding_json`, `embedding_fingerprint` | Output đã validate/redact và vector cache; không lưu raw transcript tại bảng này. |
| `suggestion_id` | GUID nullable; tham chiếu kết quả được tạo hoặc tìm lại khi trùng. |
| `attempt_count`, `next_attempt_at` | Retry bền vững, tối đa 3 lượt xử lý/phiên bản; từng bước LLM repair tối đa 3 lời gọi. |
| `lease_id`, `lease_until`, `row_version` | Claim/CAS đồng thời; chỉ owner hiện tại được ghi kết quả. Lease 15 phút, renew tối đa mỗi 2 phút khi còn chạy. |
| `created_at`, `updated_at`, `source_last_message_at` | UTC; hỗ trợ ưu tiên backlog và cửa sổ theo thời gian nguồn. |

Trạng thái: `pending → processing → completed | gap | skipped | retry | dead`; `gap → superseded` sau khi có kết quả thay thế. Claim `pending/retry` đến hạn hoặc processing hết lease, tăng attempt_count cho mỗi lần claim thành công. Retry backoff 30 phút rồi 2 giờ; lỗi lượt 3 thành dead. Lease hết hạn sau lượt 3 cũng thành dead, không claim vô hạn khi process liên tục crash. `OperationCanceledException` không ghi completed. LLM parse/provider lỗi không được biến thành skip nghiệp vụ.

Index thêm `(tenant_id,status,next_attempt_at,created_at)` và `(tenant_id,inbox_id,source_last_message_at)`. Migration idempotent một batch, không GO; dùng tên dự kiến `0126_kb_conversation_learning.sql`, kiểm tra lại số trống khi bắt đầu implement. Không chạy migration trong task tài liệu.

Claim được commit trước gọi mạng; giữ transaction ngắn. Lưu selection/embedding ngay khi bước đó thành công. Ghi suggestion + liên kết ledger + terminal state trong một transaction. Không dùng chỉ `DisableConcurrentExecution` để chứng minh chống xử lý lặp. Crash sau LLM trả lời nhưng trước checkpoint vẫn có thể phát sinh lại chi phí; không tuyên bố exactly-once lời gọi provider.

Kết quả hoàn tất/skip/gap cùng input không gọi lại LLM khi restart hoặc lượt 30 phút tiếp theo. Tin mới làm input hash mới; policy version thay đổi chỉ reprocess ứng viên còn trong cửa sổ, theo cap. Mỗi lượt xử lý tối đa 50 episode/tenant theo `Learning:MaxConversationsPerRun`; luân phiên inbox, cũ chưa xử lý trước; retry có backoff không chiếm hết lượt.

### 7.2. Mở rộng suggestion và evidence

Thêm cột nullable/default-compatible cho `kb_suggestions`:

- `requires_human_review BIT NOT NULL DEFAULT 0`: điều kiện bổ sung cho `IsAutoApprovable`, không thay flag tenant.
- `source_inbox_id UNIQUEIDENTIFIER NULL`: nguồn của V2; lịch sử giữ null.
- `base_kb_version_id UNIQUEIDENTIFIER NULL`: deployed version dùng tạo bản update/merge; kiểm tra lại trước duyệt/materialize.

Giữ `EvidenceJson` là mảng. Phần tử cũ vẫn có `conversationId`, `snippetRedacted`, `signal`; V2 thêm các trường optional:

```json
[
  {
    "conversationId": "11111111-1111-1111-1111-111111111111",
    "snippetRedacted": "Khách không mở được tài liệu; đã làm theo hướng dẫn và xác nhận mở được.",
    "signal": "resolved_procedure",
    "schemaVersion": 2,
    "inboxId": "22222222-2222-2222-2222-222222222222",
    "messageIds": ["33333333-3333-3333-3333-333333333333"],
    "messages": [
      { "id": "33333333-3333-3333-3333-333333333333", "role": "customer", "textRedacted": "Em mở được tài liệu rồi, cảm ơn chị." }
    ],
    "signals": ["resolved_procedure"],
    "conditions": ["Áp dụng cho lỗi mở tài liệu được mô tả trong nguồn"],
    "verificationNotes": "Cần kiểm tra đủ các bước hướng dẫn trong các evidence còn lại."
  }
]
```

Ví dụ trên minh họa một phần tử; một đề xuất thật phải chứa đủ chuỗi bằng chứng của nhãn. Tổng evidence tối đa 12.000 ký tự; vượt trần thì giữ pending với lý do context_incomplete, không auto. Redact xong vẫn giữ ID nguồn và role.

Dedup V2: `SHA256(canonical JSON {version:2, tenantId, inboxId, normalizedQuestion, conditions, answerFacts})`. Chuẩn hóa whitespace và sort các tập điều kiện/fact; không đưa rationale, thời gian chạy hoặc ID ngẫu nhiên vào key. Cùng input bị chặn ở ledger trước LLM; cùng tri thức từ input khác bị chặn ở suggestion/consolidate. Câu hỏi cũ có đáp án/điều kiện mới vẫn tạo được đề xuất. Không sửa hash hoặc quyết định của suggestion lịch sử.

### 7.3. Policy và activation

- Thêm `Learning:ConversationLearningV2Enabled`, mặc định false; khi true **thay** nhánh mine V1 trong cùng job, không chạy song song hai luồng. Giữ cron 30 phút và startup passive không chạy job.
- Prompt nghiệp vụ mới lấy từ `kb_versions` theo constitution, không thêm literal prompt dài trong C#. Một module quản trị `system-kb-learning-v2` giữ policy JSON versioned: `select`, `group`, `consolidate`, `merge`, `review` (string không rỗng). Asset để provision: `deploy/prompts/kb-conversation-learning-v2.json`.
- Provider hẹp `IKbLearningPolicyProvider` đọc deployed policy đúng tenant, trả cả version ID. Thiếu/hỏng policy: fail closed, giữ V2 không xử lý và log mã `learning_policy_unavailable`; không fallback về prompt mặc định không được kiểm soát.
- Module policy không được làm target consolidation, không embed vào RAG hoặc được lấy làm câu trả lời khách. Provision chọn tenant tường minh, tạo version bằng parameterized SQL qua tool deploy, không sửa version đã deployed hoặc tự chạy khi startup. Không thay prompt của lớp memory khác.

## 8. Kiểm duyệt, cập nhật KB và truy cập

### 8.1. Điều kiện auto và human

Giữ rail hiện có, bổ sung `requires_human_review=false` cho auto. Đặt true nếu có bất kỳ điều kiện: sửa câu AI sai; thông tin giá/chính sách/cam kết/lịch hoặc có hạn dùng; mâu thuẫn nguồn/KB; role chưa xác minh; chưa chắc phạm vi; merge; evidence thiếu; chưa kiểm tra được bản module đầy đủ. Scope riêng page thì dừng ở gap như mục 4.2.

Nội dung thông thường đã có module/test, không thuộc nhóm trên vẫn dùng rail cũ và flag tenant. Module mới/accuracy null chờ người. Không thay đổi `tenants.require_kb_human_review` khi rollout. `KbSuggestion.IsAutoApprovable` phải tự chặn requires_human_review để mọi caller đều tôn trọng.

### 8.2. Bảo toàn nội dung module

Catalog excerpt chỉ dùng chọn target/op. Khi update/merge, phải tải **toàn bộ** deployed content của target đã xác thực thuộc tenant, gọi bước merge dùng policy và bản nháp để tạo bản thay thế đầy đủ. Không dùng 500 ký tự excerpt làm bản thay thế. Trần nội dung target 60.000 ký tự; vượt trần ghi gap `module_context_too_large`, không ghi đè.

Lưu `base_kb_version_id`. Trước approve tự động hoặc thủ công, so deployed version với base trong cùng transaction khóa module: khác thì giữ pending, trả HTTP 409 `kb_suggestion_base_changed` khi thao tác qua API. Người phụ trách cần tái tạo đề xuất trên bản mới; không âm thầm ghi đè. Null base của đề xuất lịch sử giữ luồng hiện tại, không giả định có bảo vệ concurrency mới.

Tái dùng materializer và version rollback. Không mở rộng sang thiết kế lại deployment ledger ở phase này. Nếu embed/deploy lỗi phải giữ lỗi rõ ràng và dùng recovery KB hiện có; UI không hiển thị “agent đã dùng được” chỉ vì DB approved.

### 8.3. API và UI

- Giữ endpoint suggestions cũ, thêm ba trường suggestion mới vào DTO/client dưới dạng additive. UI đọc được evidence V1/V2, nhãn năm nhóm, điều kiện và lý do cần người.
- Thêm `GET /api/kb/learning-gaps?page=1&pageSize=50`, quyền `kb:read`; trả envelope `{items,total,page,pageSize}`. Item: `{id,question,reasonCode,conversationCount,sourceInboxId,createdAt,updatedAt}`; không có đáp án đoán, vector hoặc provider exception. PageSize mặc định 50, tối đa 200; chỉ gap còn active mới xuất hiện.
- Tận dụng `IUserInboxResolver`/`ApplyInboxScope` cho nguồn V2 ở cả list/detail/approve/reject và gaps. Caller ngoài tenant không thấy dữ liệu; caller không có inbox nguồn không xem hoặc duyệt được nguồn đó. Admin chỉ vượt phạm vi nếu resolver hiện hành cho phép.
- Evidence V1 thiếu inbox: xác định inbox từ conversation IDs và kiểm tra quyền trước khi trả snippet; không suy ra “null nghĩa là ai cũng xem”. Nếu không còn nguồn xác minh được thì ẩn snippet, giữ metadata lịch sử được phép xem.
- Không tạo endpoint public lấy transcript raw. Khi người dùng mở hội thoại nguồn, tiếp tục authorization inbox hiện có. Notification chỉ có count/link, không chứa nội dung nguồn.
- UI có khối “Khoảng trống tri thức” riêng; đề xuất có thể sửa trước duyệt như hiện tại. Tri thức chưa duyệt không xuất hiện trong RAG.

## 9. Acceptance criteria — EARS

| ID | Yêu cầu |
|---|---|
| AC-01 | WHEN job chạy THE SYSTEM SHALL giữ cron 30 phút và chọn đúng một luồng V1 hoặc V2 theo activation. |
| AC-02 | WHEN tạo episode THE SYSTEM SHALL giữ chuỗi nhiều tin, role, thứ tự và đủ điều kiện; IF vượt trần/thiếu ngữ cảnh THEN không chưng cất thành sự thật. |
| AC-03 | WHILE một tin chưa sent hoặc role chưa xác minh THE SYSTEM SHALL loại tin chưa sent và không gán bằng chứng “sale sửa AI” từ role mơ hồ. |
| AC-04 | WHEN selection trả nhãn THE SYSTEM SHALL kiểm tra ID/role/thứ tự tối thiểu của cả năm nhóm; IF chỉ chào/ok/không có tri thức THEN skip. |
| AC-05 | WHEN gom câu lặp THE SYSTEM SHALL đếm >=3 hội thoại khác nhau/7 ngày trong cùng inbox, nhận paraphrase khi semantic provider hoạt động và không gộp sai điều kiện. |
| AC-06 | IF nhóm lặp thiếu đáp án THEN THE SYSTEM SHALL tạo gap hiển thị được, không tạo KB answer; WHEN có đáp án mới THEN xét lại và supersede gap sau thành công. |
| AC-07 | WHEN chạy lại input không đổi THE SYSTEM SHALL dùng ledger trước LLM; IF bước trước thành công/bước sau lỗi THEN tái dùng checkpoint; restart/concurrency không tạo suggestion trùng. |
| AC-08 | WHEN câu hỏi có đáp án/điều kiện mới THE SYSTEM SHALL cho phép đề xuất mới dù đã có suggestion cũ cho câu hỏi đó. |
| AC-09 | WHEN persist hoặc gửi transcript vào LLM THE SYSTEM SHALL redact/validate; evidence phải gồm câu hỏi và câu trả lời nguồn, không chỉ một trích câu hỏi. |
| AC-10 | IF require-human hoặc tenant flag bật hoặc thiếu đo accuracy hoặc reviewer không approve THEN THE SYSTEM SHALL giữ pending và chặn auto ở Domain. |
| AC-11 | WHEN update/merge THE SYSTEM SHALL dùng full target và kiểm base version trước ghi; IF base đổi THEN giữ pending và báo conflict. |
| AC-12 | WHEN đọc/duyệt nguồn THE SYSTEM SHALL kiểm tenant/inbox; IF phạm vi tri thức riêng page/chưa rõ THEN không đưa vào KB chung. |
| AC-13 | WHEN người duyệt nội dung THE SYSTEM SHALL dùng KB versioning/embed hiện có; chỉ xác nhận ChatAgent dùng được sau kiểm retrieval và câu hỏi kiểm chứng độc lập. |
| AC-14 | IF LLM/policy/embedding lỗi THEN THE SYSTEM SHALL ghi trạng thái đúng, retry bounded hoặc degraded exact-match; không giả thành công và không làm chết tenant khác. |

## 10. Lỗi và vận hành

| Tình huống | Xử lý |
|---|---|
| Policy thiếu/hỏng | Không gọi LLM cho tenant đó; mã learning_policy_unavailable; không đổi dữ liệu KB. |
| LLM timeout/JSON hỏng/ID bịa | Repair tối đa 3; chưa được thì retry ledger theo backoff, không terminal skip. |
| PII redactor lỗi | Không gọi LLM/persist nội dung chưa redact; retry với mã pii_redaction_failed. |
| Semantic embedding thiếu/lỗi/hash | Exact-match vẫn chạy; metric semantic_degraded; chưa đạt nghiệm thu paraphrase live. |
| Input bị xóa hoặc inbox inactive | skipped/source_unavailable, không tạo KB; snippet nguồn tuân thủ retention/xóa hiện hành. |
| Hai worker claim cùng input | Unique key + CAS lease chỉ cho một owner commit; unique suggestion là hàng rào cuối. |
| Process chết trong pipeline | Hết lease được claim lại; dùng checkpoint đã commit; có thể lặp lời gọi mạng chưa checkpoint. |
| Module đổi sau khi tạo suggestion | Không approve/materialize từ base cũ; HTTP 409 cho thao tác thủ công. |
| Embedding KB lỗi sau approve | Không báo deployed; hiển thị lỗi và dùng recovery của KB, không tự tạo nhiều version để thử lại mù. |

Structured summary mỗi tenant/lượt: scanned, selected, cached, skipped_by_reason, gaps, pending, auto_approved, retry, dead, semantic_degraded; log ID/count/thời lượng và token/cost hiện có, không log nội dung/credential. Cap episode/nhóm, retry và ledger giúp giới hạn xử lý; không tuyên bố hard-cap tổng USD chỉ từ cap hội thoại.

Evidence V2 và selection derived phải tham gia retention/xóa theo nguồn: tối đa 30 ngày cho trích đoạn nguồn; sau purge giữ hash/ID/count/trạng thái khi được phép, xóa selection/evidence text và vector câu hỏi tương ứng. Nội dung KB đã được duyệt là tài liệu nghiệp vụ đã redact, không lưu nguyên transcript. Không xóa ledger hash terminal rồi khiến nguồn cũ bị xử lý lại; nguồn ngoài cửa sổ không được backfill tự động.

## 11. Kiểm chứng và Definition of Done

- Unit/fake LLM: fixtures đủ năm nhóm và ca âm; kiểm parser/IDs/roles, giữ điều kiện, không học từ tin chưa gửi, dedup theo nội dung, human gate.
- SQL Server thật cô lập: migration replay, unique/CAS/lease/restart/checkpoint, tenant/inbox isolation, atomic suggestion+ledger, base-version conflict. SQLite/mock không thay thế bằng chứng locking SQL Server.
- API/FE mock: schema cũ/mới, gap không có đáp án, quyền truy cập, 409 giữ form sửa, lỗi deploy không thành thông báo thành công.
- Pilot provider thật trên hội thoại đã ẩn danh: tối thiểu 5 mẫu dương/nhóm và 10 mẫu âm gồm role mơ hồ, giá riêng, khác khóa, thiếu câu trả lời và phản hồi “ok”. Người phụ trách kiểm tra ứng viên và điều kiện; mục tiêu precision ứng viên >=90%, không có ca sai phạm vi hoặc mất điều kiện trong bộ pilot. Báo cả false negatives; chưa gọi đây là accuracy toàn hệ thống.
- Đo chất lượng ChatAgent bằng bộ câu hỏi độc lập do người phụ trách xác nhận đáp án, so trước/sau cùng cấu hình; không dùng chính đáp án model mới sinh làm chuẩn. Không giảm điểm bộ regression KB hiện có.
- Giữ `*/30 * * * *`, không tác động memory khách/agent và KB compression; V2 off phải giữ V1 hoạt động như baseline.
- Có backup, rollout thử, kiểm hai lượt worker qua restart, cách tắt V2 và KB version rollback cho dữ liệu đã được áp dụng. Tắt V2 chỉ dừng luồng chọn mới, không tự hoàn tác KB đã duyệt.

## 12. Quyết định và phần review còn lại

Năm nhóm, chọn nhiều tin, gap thiếu đáp án, source evidence và giữ gate đã được người dùng đồng ý. Các con số context/semantic threshold/lease, schema ledger và policy provisioning là đề xuất kỹ thuật của tài liệu này; phải review qua plan trước khi implement. Không có câu hỏi nghiệp vụ bắt buộc đang chặn việc lập tài liệu.

Estimate trước đó 1–2 ngày là ước lượng sơ bộ cho cải tiến mining/prompt. Phạm vi hoàn chỉnh ở đây còn có durable dedup, gom semantic, gap UI, quyền nguồn và regression SQL Server; cần ước lượng lại sau review, không dùng con số cũ làm cam kết.
