---
title: Text-to-image search with multi-view SigLIP2 retrieval and local query expansion
status: planned
created: 2026-11-20
updated: 2026-11-20 (after review: multi-view + Gemma expansion, RRF tier-1, hybrid threshold,
  person branch Phase 2, ef + int8 quant, generation-based result cache)
---

# Text → ảnh: đặc tả triển khai

## 1. Mục tiêu

Thêm tính năng tìm ảnh bằng câu mô tả tự nhiên (không OCR), đạt cả hai mục tiêu:
**tốc độ (một request, một gọi Qdrant)** và **độ chính xác (multi-view + exact max-cosine scoring + ngưỡng hybrid)**.

UI thêm tab **“Tìm bằng text”**,
([Search.tsx](../../frontend/src/pages/Search.tsx)).

### Đã quyết định

| # | Quyết định | Ghi chú |
|---|---|---|
| D1 | Text tower **SigLIP2** (model hiện có, vector 768-d, cùng collection `hwng_photos`) | Không tạo collection mới, không re-index |
| D2 | **Multi-view**: câu query → N views → N kNN, fuse RRF trong Qdrant (reuse `Prefetch` + `FusionQuery` của `hybrid_query`) | N = 2 view rule-based luôn chạy + ≤ 3 views Gemma (bật/tắt được, cache) |
| D3 | **Gemma quantized (ONNX, int8), CPU** sinh views; cache theo query chuẩn hóa; **mặc định `expand=false`** (đường base nhanh, không phụ thuộc Gemma); `expand=true` là đường opt-in chậm: chạy đồng bộ tới timeout rồi fallback V0+V1, kết quả base vẫn được cache | Gemma chỉ sinh text, **không** dùng làm embedding; không chặn tốc độ nền |
| D4 | **Exact scoring tầng 2: `S(p) = max(cos(V0,p), λ·max_{i>0} cos(Vi,p))`** (V0 = anchor câu gốc; λ giảm giá view expansion vì multiple comparisons), chỉ tính trên ≤ `candidate_limit` candidates | Cùng 1 model → chấm trực tiếp, KHÔNG RRF ở tầng này |
| D5 | **Ngưỡng hybrid**: `T_eff = max(T_TEXT, α · S_top1_pool)`, có nút tắt (tắt = luôn trả top-K) | `α` (margin) là tham số mới trong panel |
| D6 | **Person branch (Phase 2 ngay sau MVP)**: query khớp `Person.name` → kNN MaxSim trên multivector `ref` của collection `hwng_persons`, RRF với nhánh text | Schema response đã fusion-friendly từ MVP |
| D7 | **Van tốc độ ANN**: expose `ef` (HNSW) theo request + bật **int8 scalar quantization** (rescore full-precision) trên vectors `dino`/`siglip2` | Config mới, Qdrant in-place, không re-index |
| D8 | **Result cache theo "thế hệ"**: LRU (query+views+params+generation) → O(1) cho query lặp; generation bump mỗi lần ghi vectors (`upsert`/`delete`/`set_faces`) | Không cache stale: ingest qua chính process này |
| D9 | MVP **không** có: BM25, caption ảnh, fine-tune, OCR | Giữ nguyên Phase 3+ |

### Phạm vi Phase 1 (MVP)

1 view câu gốc + 1 view keywords (rule-based) + Gemma expansion (cached, opt-in) → RRF trong
Qdrant → `S(p) = max cos` → `T_eff` hybrid → top-K. Result cache theo generation. `ef` + int8.

### Cam kết tốc độ & độ chính xác so với ảnh→ảnh

- **Tốc độ (đường base, `expand=false`, cache miss)**: ngang hàng ảnh→ảnh — 1 forward text
  (N views batched, ~20–40ms CPU) + 1 gọi Qdrant (N prefetch + RRF, cùng pattern `hybrid_query`)
  + exact re-score ≤ `candidate_limit`. Không có bước nào đắt hơn tương ứng của ảnh→ảnh.
- **Tốc độ (query lặp cùng generation)**: nhanh hơn ảnh→ảnh — generation cache trả O(1).
- **Tốc độ (`expand=true`)**: không cam kết p95 như đường base; timeout là hard cap, cold run
  Gemma có thể vài giây (cache chỉ loại bỏ từ query thứ hai). Đây là trade-off user tự chọn.
- **Độ chính xác**: cùng kỷ luật toán với ảnh→ảnh (ANN pool → exact cosine → threshold, L2
  normalize hai phía, max-cosine như MaxSim face). Điểm yếu cấu trúc: text chỉ có 1 kênh
  semantic (SigLIP2), ảnh query có 3 kênh (dino/siglip/face) → query "tên người" đạt chuẩn
  ảnh→ảnh nhờ **Phase 2 (person branch)**, không phải MVP. Default `T_TEXT`/`α` chỉ "đúng" sau
  khi có calibration report (mục 7); trước đó tính năng chạy ở chế độ "cảnh báo đang calibrate".

## 2. Quy tắc toán học xuyên suốt (định luật fusion của spec này)

> **Cùng không gian vector (cùng model, L2-normalized) → chấm trực tiếp (cosine) và fuse bằng
> max/mean. Khác không gian (khác model) → không được cộng điểm; fuse bằng thứ hạng (RRF).**

- **Tầng 1 (thu thập candidate, trong Qdrant)**: N kNN view text → **RRF** (`k=60`). Tầng này
  *chỉ quyết định pool*, không quyết định rank cuối (rank cuối tính lại bằng cosine chính xác).
  → Hàm fusion ở đây quan trọng cho recall, không cho độ chính xác điểm.
- Nếu Gemma expansion bật (`expand=true`), nó chạy đồng bộ trước Qdrant và có thể vượt latency
  ảnh→ảnh. Không hứa p95 nhanh hơn khi Gemma bật; timeout là hard upper bound. Đường nhanh mặc định
  là V0+V1, Gemma opt-in. Gemma cache chỉ loại bỏ latency sau query đầu tiên, không query cold.
- **Tầng 2 (xếp hạng, app code, ≤ `candidate_limit` vector)**: MVP phải tránh dùng `max` trần
  trên mọi paraphrase như điểm relevance duy nhất: càng nhiều view thì max càng tăng do multiple-
  comparisons, và 1 view bịa/loãng có thể kéo ảnh sai lên. Dùng V0 (câu gốc) làm relevance
  anchor; các view khác chỉ tăng recall candidate. Điểm final đề xuất:
  `S(p) = max(cos(V0,p), λ * max_{i>0} cos(Vi,p))`, `λ ∈ [0,1]`, mặc định `0.85`, sau đó
  calibrate. Trả riêng `siglip_cos_primary` và `siglip_cos_expansion_max` để kiểm tra hiệu ứng.
  Tất cả view vẫn cùng SigLIP space; không dùng RRF cho exact score. Threshold so với `S(p)`.
- **Phase 2** (person branch): nhánh face (ArcFace) là **không gian khác** nhánh text (SigLIP2)
  → fuse 2 nhánh bằng RRF ở tầng 1, tầng 2 trả về cả `siglip_cos` (S text) lẫn `person_cos` (MaxSim
  face) để UI/client tự giải thích; quyết định "giữ ảnh nào" vẫn dựa S(p) text hoặc margin tương
  đối trên mỗi nhánh — không cộng hai cosine lại.

## 3. Luồng backend (MVP)

```
text query
  → normalize (strip, gộp whitespace, ≤ TEXT_MAX_CHARS, reject rỗng)
  → views: V0 = câu gốc; V1 = keywords (bỏ stopword); [+ V2..V4 = Gemma (cached, có timeout)]
  → embed batch N views (1 lần forward SigLIP2 text tower, L2-normalized, cached theo view+model_version)
  → Qdrant: 1 query_points, prefetch = N kNN (siglip2, ef, int8-rescore) + RRF(k=60, limit=candidate_limit)
  → [result cache theo generation: hit → bỏ qua 2 bước trên]
  → tầng 2: S(p) = max(cos(V0,p), λ * max_{i>0} cos(Vi,p)) cho ≤ candidate_limit điểm
  → T_eff = max(T_TEXT, α · S_top1_pool)  (hoặc bỏ qua nếu tắt threshold)  (nếu threshold bật)
  → lọc S(p) ≥ T_eff → sort S giảm (tie: rrf_score giảm) → cắt K
```

### 3.1 Normalize và giới hạn

- `normalize_text_query(text)`: trim, gộp whitespace, reject rỗng, enforce `TEXT_MAX_CHARS` (mặc
  định 300). Không lowercase (giữ nguyên tên riêng), không bỏ dấu.
- **Trần input của text tower**: SigLIP2 (Gemma tokenizer) có `text_max_len` (~256 tokens).
  `embed_text` phải kiểm tra độ dài tokens sau tokenize; nếu vượt → cắt và **trả cờ
  `truncated=True`** trong response (UI cảnh báo "query dài đã bị cắt"). Đây là lỗi im lặng
  phổ biến nhất phải bắt.
- Không log query gốc trong log thường; log độ dài hoặc hash (cache key) nếu cần.

### 3.2 Views

- **V0 (full)**: câu gốc sau normalize.
- **V1 (keywords)**: loại stopword tiếng Việt (~30 từ: "tại, trong, của, là, một, các, có,
  đã, được, với, và, nhưng, hoặc, từ, cho, khi, về, ra, đến, lên, xuống..."), giữ đúng từ còn
  lại (bảo toàn order). Nếu kết quả < 3 ký tự → bỏ V1 (tránh view vớ vẩn).
- **V2..V4 (Gemma, tùy chọn, opt-in)**: Gemma quantized ONNX int8 (config `TEXT_EXPANDER_MODEL`):
  - **Request flag `expand` mặc định `false`** — đường base không bao giờ chờ Gemma; latency
    nền giữ ngang hàng ảnh→ảnh. Chỉ khi request (hoặc user) bật `expand=true` mới gọi expander.
  - Config `TEXT_EXPANDER_ENABLED` quyết định có **load** model hay không (mở = khả dụng);
    request `expand=true` trên server không có expander → chạy V0+V1 + cờ `expanded=false`.
  - Prompt (tiếng Việt): sinh JSON array tối đa 3 câu diễn đạt khác của cùng nội dung hình ảnh
    (góc nhìn, chi tiết, bối cảnh), **chỉ dùng từ có trong câu gốc hoặc từ chung** (chống bịa
    entity: variant chứa chữ in hoa/tên riêng không có trong câu gốc → loại).
  - Output validate: list[str], 1–3 phần tử, mỗi phần tử 3–120 ký tự; sai format → bỏ hết.
  - **Cache** theo (hash query chuẩn hóa + model version), max ~512 entries; **timeout theo
    config** (mặc định 6s — đủ cho cold run 4B-quantized; query lặp hit cache thì rẻ) — quá →
    fallback V0+V1 và ghi cờ `expanded=False` trong response. Kết quả V0+V1 của cùng query vẫn
    được result-cache (generation cache), nên lần sau query này là O(1) dù expander đã fail.
  - Gemma load ở startup (`main.py` lifespan) như SigLIP2/InsightFace, fail mềm: không tải được
    → tính năng chạy tiếp bằng V0+V1 (không 500).

### 3.3 Embed text

Mở rộng `Embedder` ([models.py](../../backend/app/models.py)):

```python
def embed_text(self, texts: list[str]) -> tuple[list[np.ndarray], bool]:
    """(N L2-normalized float32 SigLIP2 text vectors, truncated). One batched forward."""
```

- Tokenizer load **trong `Embedder.__init__`** (không lazy theo request): tránh vài giây
  latency request đầu và không thread-safe khi load đồng thời.
- 1 lần forward batch cho cả N views (dùng cùng `self._lock`, `torch.inference_mode()`).
- Output phải về **float32 trước khi normalize** (model fp16 trên CUDA), shape = `siglip_dim`
  (assert một lần ở init).
- **Invariant test bắt buộc**: cặp (caption thật của ảnh, ảnh đó) phải có cosine cao hơn cặp
  ngẫu nhiên trên ~50 mẫu trong fixture. Test này chặn trường hợp "lấy sai layer/pooler" làm
  lệch toàn bộ không gian (mọi threshold sau đó vô nghĩa).
- Cache vector text: LRU theo (text chuẩn hóa + `model_version`), 256–512 entries, thread-safe.

### 3.4 Qdrant: retrieval tầng 1

Mở rộng `PhotoStore` ([store.py](../../backend/app/store.py)):

```python
def text_query(self, views: list[np.ndarray], candidate_limit: int,
               ef: int, score_threshold: float | None) -> list[StoredPoint]
```

- Một `query_points` duy nhất: `prefetch = [Prefetch(query=v, using=SIGLIP,
  limit=candidate_limit, parameters={"ef": ef}) for v in views]`,
  `query = FusionQuery(Fusion.RRF)` — **cùng pattern, cùng helper RRF của `hybrid_query`**.
- `with_payload=True`, `with_vectors=[SIGLIP]` (không tải DINO/FACE — text search không cần).
- **int8 quantization**: `ensure_collection` thêm `quantization_config = ScalarQuantization
  (int8, rescore=true, always_rescore=false)` vào vectors `dino` + `siglip2` (in-place, Qdrant
  tính quant từ vectors có sẵn, không re-index). HNSW traverse bằng int8, **rescore full
  precision** nên sai số không ảnh hưởng threshold; lợi ích là bộ nhớ ~4× và traverse nhanh hơn.
- **`ef`**: tham số `EF` (env `EF`, mặc định 128; request override 16–512). `ef` và `limit`
  điều khiển hai khía cạnh khác nhau; **không bắt buộc `ef ≥ candidate_limit`** vì Qdrant có thể
  clamp/tối ưu nội bộ và high ef tăng latency. Default `ef=max(128, candidate_limit)` bị tránh
  nếu candidate_limit lớn. Tuning bằng benchmark recall@candidate_limit vs latency; expose riêng.
  Bất biến chỉ `candidate_limit ≥ K`. Ở Qdrant, search params có thể nằm trên top query hoặc mỗi
  Prefetch tùy API phiên bản: implement phải verify với qdrant-client/Qdrant server đang pin và
  test request integration, không giả định dict shape trong pseudocode.

### 3.5 Tầng 2: exact MaxSim scoring + ngưỡng hybrid

Hàm thuần trong [search.py](../../backend/app/search.py):

```python
def score_text_candidates(q_views: np.ndarray, points: list[StoredPoint],
                          lambda_: float) -> list[TextCandidate]:
    # V0 = q_views[0] (câu gốc). primary = cos(V0, p).
    # expansion = max(cos(Vi, p)) cho i>0 (rỗng nếu không có view expansion).
    # S(p) = max(primary, lambda_ * expansion).
```

- V0 (view index 0) là **anchor**: cosine của nó luôn tính đầy đủ. Các view Gemma chỉ nhân λ.
  Khi `expand=false`, chỉ có V0+V1 (rule-based), V1 vẫn được tính như anchor-equivalent
  (V0 và V1 cùng nguồn người nhập, không bị bịa), nên λ chỉ áp cho view *Gemma* (index
  ≥ `2`). Thiết kế đơn giản nhất: `λ` nhân mọi view i ≥ 2; V0 và V1 dùng coefficient 1.0.
- `T_eff = max(t_text, alpha * S_max)` với `S_max` = S cao nhất trong pool (nếu pool rỗng →
  không có kết quả). `alpha ∈ [0, 1]` (mặc định 0.6): α=0 → chỉ sàn tuyệt đối; α→1 → rất chặt.
- **Tắt threshold** (`use_threshold=false`): luôn trả top-K (UI có switch; hữu ích khi chưa
  có calibration).
- Giữ ảnh nếu `S(p) >= T_eff` (inclusive). Sort: `S` giảm, tie-break `rrf_score` giảm, rồi
  tie-break id — stable và giải thích được. Cắt `K`.
- Text search **không có `exclude_id`** (khác image search: không có "ảnh gốc" để trừ).

### 3.6 Result cache theo generation (D8)

- **Generation counter** (module-level int trong `PhotoStore` hoặc service riêng): bump khi
  `upsert`, `delete`, `set_faces` (mọi việc làm thay đổi vectors/points). Person labels
  (`set_person_payload`) **không** bump (không đổi vectors → không đổi kết quả text search).
- Cache LRU: key = (hash query chuẩn hóa, N views hash, params hash, generation) →
  (results, timing). Hit khi cùng generation.
- Giới hạn 128 entries (~mấy chục MB). Chỉ process-local; `replicas: 1` (swarm) hiện tại →
  an toàn; nếu scale ≥ 2 replicas, cache có thể stale ngắn — document, không chặn.

## 4. API contract

### Endpoint

```http
POST /api/search/by-text
Content-Type: application/json
x-api-key: ...
```

```json
{
  "text": "Tổng Bí thư phát biểu tại hội nghị",
  "t_text": 0.20, "margin": 0.60, "use_threshold": true,
  "k": 30, "candidate_limit": 200, "ef": 128,
  "expand": false
}
```

- `expand` **mặc định `false`** → đường base nhanh (V0+V1), không gọi Gemma.
- `expand=true` → opt-in chạy expander (đồng bộ tới `text_expander_timeout_s` rồi fallback);
  kết quả base vẫn được cache.
- Body (không query string) để câu text không ra access log.

Response:

```json
{
  "query": {"text": "...", "views_used": 2, "expanded": false, "truncated": false},
  "params": {"t_text": 0.20, "margin": 0.60, "t_eff": 0.21, "k": 30,
             "candidate_limit": 200, "ef": 128, "use_threshold": true},
  "results": [
    {"id": "uuid", "thumb": "https://...", "path": "https://...",
     "width": 2560, "height": 1708,
     "siglip_cos": 0.286, "person_cos": null, "matched_by": "text", "rank": 1}
  ],
  "candidates": 200,
  "cache_hit": false,
  "timing_ms": {"expand": 0, "embed": 21.3, "qdrant": 9.4, "post": 0.7, "total": 31.4}
}
```

- `siglip_cos` = S(p) (max-cosine tầng 2). **Không có `dino_cos`/`face_cos` trong MVP**.
- `person_cos` + `matched_by` luôn có (MVP: `null` / `"text"`) — **fusion-friendly cho Phase 2**:
  Phase 2 chỉ lấp 2 field này, không đổi shape response.
- Lỗi: query rỗng/quá dài → 422; Gemma không tải được → chạy fallback (không lỗi); Qdrant lỗi
  → 502 kèm message.

## 5. Config (env) và health

Mở rộng [config.py](../../backend/app/config.py):

```python
t_text: float = Field(0.20, ge=-1.0, le=1.0)     # sàn tuyệt đối; calibration sẽ hiệu chỉnh
margin: float = Field(0.60, ge=0.0, le=1.0)      # α của T_eff
ef: int = Field(128, ge=16, le=512)
text_max_chars: int = Field(300, ge=1, le=1000)
text_cache_size: int = Field(256, ge=0, le=4096)
text_result_cache_size: int = Field(128, ge=0, le=1024)
text_expander_enabled: bool = True
text_expander_model: str = "gemma-4b-onnx-int8"   # HF id chọn lúc implement (bản ~4B quantized;
                                                   # fallback 2B nếu p50 > 1.5s trên CPU)
text_expander_timeout_s: float = Field(6.0, ge=0.5, le=30.0)  # hard cap cho đường opt-in expand=true
int8_quantization: bool = True                    # bật scalar quantization khi ensure_collection
```

- `GET /api/config` thêm: `t_text`, `margin`, `ef`, `text_search_enabled`, `expander_enabled`.
- `GET /api/health` thêm: `int8_quantization: bool`, `expander: str | None` (model name hoặc
  "unavailable").
- **Lưu ý "Gemma 4B"**: dòng Gemma chính thức có 2B/9B (gen-2) và 2B/7B (gen-1); "4B" ở đây là
  yêu cầu kích thước ~4B (ví dụ build 4B quantized hoặc gemma-2-3b làm chuẩn). Chọn HF id cụ thể
  **lúc implement theo benchmark CPU thật** (p50 forward 3 câu paraphrase ≤ ~1.5s để cache
  có ý nghĩa), ghi lại trong report.

## 6. UI: tab “Tìm bằng text”

- Route `/text-search`, menu item **“Tìm bằng text”** trong [App.tsx](../../frontend/src/App.tsx).
- Page `frontend/src/pages/TextSearch.tsx` + `components/TextResultSection.tsx` +
  `components/TextParamsPanel.tsx`, layout clone của `Search.tsx` (Row/Col 8-16, Card trái,
  kết quả phải, timing tags, Skeleton/Spin/Alert giống hệt).

**Bố cục trái (query):**

```
┌ Tìm bằng text ────────────────────────┐
│ [textarea: "Tổng Bí thư phát biểu…"]  │
│  42/300 ký tự        [Tìm] [Xóa]      │
│  ☐ Mở rộng câu hỏi (Gemma)            │  ← mặc định TẮT (đường nhanh)
└────────────────────────────────────────┘
┌ Tham số ──────────────────────────────┐
│ T_TEXT (sàn, siglip ≥)      = 0.20    │ slider -0.1..0.8
│ Margin α (T_eff = max(T, α·top1))     │ slider 0..1 (0 = chỉ sàn tuyệt đối)
│ ☑ Dùng ngưỡng lọc  (tắt = luôn top-K) │
│ K = 30 · Ứng viên = 200 · ef = 128    │
│ ☑ Hiện điểm số                        │
└────────────────────────────────────────┘
```

- Submit explicit (nút + `Ctrl/Cmd+Enter`), không live-search (tránh burn GPU/CPU).
- `expand` (switch "Mở rộng câu hỏi"): **mặc định tắt** để giữ latency ngang ảnh→ảnh; bật mới
  gọi Gemma (có thể chậm, có timeout). Nếu server không có expander → switch tắt kèm tooltip.
- **Kết quả phải**: card giống `ResultSection` (preview group, grid, "Tìm tiếp từ ảnh này" →
  `/search?photo_id=<id>`). Score tags khi bật: `siglip 0.286` (xanh nếu ≥ T_eff), `rank #n`.
  Cờ trạng thái: `+4 views (Gemma)` / `+2 views`, `query bị cắt` (vàng), `cache hit` (xám).
- Empty state: `Không có ảnh vượt T_eff = 0.21. Giảm T_TEXT/margin hoặc mô tả cụ thể hơn.`
- Abort request cũ khi query mới (pattern `AbortController` của Search.tsx).

## 7. Calibration `T_TEXT` + `α`

Cosine text–image của SigLIP2 **không cùng phân bố** với image–image (T_MIN=0.50 không áp
dụng). Quy trình:

1. Dataset: 30–50 câu query VN (ngắn/dài/tên người/địa điểm/sự kiện), mỗi câu 5–20 ảnh relevant
   đánh dấu tay (người thật trong kho), gồm hard negatives (cùng người-khác sự kiện, cùng
   chỗ-khác người, query chỉ tên riêng).
2. Chạy search, thu (query, pool scores, ground-truth), tính: Recall@K, Precision@K, MRR theo
   từng (T_TEXT, α); latency p50/p95 theo (N views, ef, quant).
3. Chọn (T_TEXT, α) làm production default theo mục tiêu: recall-lean (α ~0.7, T_TEXT thấp)
   hay precision-lean (α ~0.85, T_TEXT cao hơn). Ghi benchmark vào `plans/reports/`.
4. Trước khi calibrate xong: ship với `use_threshold` bật nhưng UI có switch tắt, tag cảnh
   báo "ngưỡng đang calibrate".

## 8. Tổng hợp "toán học cho tốc độ + chính xác" (định lý thiết kế)

| Cơ chế | Tầng | Toán học | Kết quả |
|---|---|---|---|
| Multi-view + RRF (tầng 1) | ANN | `score = Σ_v 1/(60+rank_v)` — scale-free, quyết pool | Recall ↑ (ảnh đúng chỉ cần top ở 1 view) |
| Max-cosine (tầng 2) | exact | `S(p)=max_i cos(q_i,p)` — "khớp nếu một view khớp mạnh" | Rank + điểm chính xác, giải thích được |
| Ngưỡng hybrid | lọc | `T_eff=max(T_TEXT, α·S_top1)` — sàn tuyệt đối + margin tương đối theo pool | Ổn định giữa query cụ thể / query chung |
| int8 + rescore | HNSW | quant int8 traverse, rescore float32 | Memory 4×, traverse nhanh, sai số không chạm threshold |
| `ef` | HNSW | ef ↑ → recall ANN ↑ / latency ↑ (bất biến: ef ≥ candidate_limit) | Knob speed/accuracy rõ ràng |
| Generation cache | app | key = (q, views, params, gen); gen bump khi vectors đổi | Query lặp = O(1), không stale |
| Embed cache | app | key = (view + model_version) | Lặp view (V0/V1 tái diễn) miễn phí |
| Batch 1 forward | model | N views trong cùng 1 forward (padding rẻ) | Multi-view gần như không tốn thêm latency |

Bất biến kiểm tra được (test): `candidate_limit ≥ K`; int8 rescore → cosine của top-1 phải bằng
cosine full-precision (tolerance 1e-3) trên fixture. `ef` không ép bất biến với `candidate_limit`;
nó là tuning knob có test recall/latency riêng.

## 9. Tests bắt buộc

**Hàm thuần** (mới, không cần model/Qdrant):
- `normalize_text_query` (trim/gộp/length/empty), list stopword VN cho view keywords.
- Gemma output validation (sai format → bỏ; entity bịa → loại variant).
- `score_text_candidates`: max-cosine đúng, L2 normalize hai phía, bỏ điểm thiếu siglip,
  sort + tie-break, không có exclude_id.
- Ngưỡng: `T_eff` công thức, `use_threshold=false`, α=0, pool rỗng.
- Cache key + generation bump (ghi vectors → cache miss; đổi person labels → cache vẫn hit).

**Model/store**:
- `embed_text`: float32, shape `siglip_dim`, norm ≈ 1, batch N; invariant caption-ảnh
  (mục 3.3); truncation flag.
- `text_query`: đúng `using="siglip2"`, N prefetch + RRF, `ef` truyền vào, with_vectors đúng.
- int8 quantization bật: search vẫn trả cosine đầy đủ (rescore) — fixture so float32 vs int8.

**API/UI**:
- POST valid/empty/quá dài; override params; `expand` (mặc định false) không gọi expander khi
  tắt, gọi khi bật + fallback đúng; `cache_hit`; 401 thiếu key. Frontend: `tsc -b` + `pnpm build`,
  abort query cũ, empty/loading, navigate sang image search.

**Tốc độ (regression gate)**: benchmark p50/p95 cho (1) base `expand=false` cache-miss so với
ảnh→ảnh cùng điều kiện — base không được chậm hơn 1.5×; (2) query lặp (generation cache hit)
phải rẻ hơn hẳn (O(1)). Chạy trong test hoặc script benchmark, không để CI chỉ so số tuyệt đối.

## 10. File dự kiến

Backend: `config.py`, `models.py` (tokenizer + `embed_text` + expander + caches),
`store.py` (`text_query`, quantization trong `ensure_collection`, generation counter),
`search.py` (views, scoring, `TextSearchService`), `schemas.py`, `api.py`
(`POST /api/search/by-text`), `main.py` (load expander + services), `tests/test_text_search.py`,
`.env.example`, `README.md`.

Frontend: `api.ts`, `App.tsx` (menu + route), `pages/TextSearch.tsx`,
`components/TextResultSection.tsx`, `components/TextParamsPanel.tsx`, `index.css` (nếu cần).

Không đổi schema Qdrant cho `hwng_photos` (chỉ thêm quantization config + `ef` là in-place,
không re-index); không re-embed ảnh.

## 11. Phase 2 (ngay sau MVP): person branch

1. Match tên: chuẩn hóa (lowercase + bỏ dấu) query so với `Person.name` của mọi person
   (dài ~vài chục–vài trăm → scan payload; fuzzy: cosine trên embedding **cái tên** qua chính
   text tower SigLIP2, ngưỡng 0.85; hoặc difflib ≥ 0.85 nếu không muốn tốn forward).
2. Với person khớp (≤ 3 person): lấy refs (multivector `ref`) của person đó — kNN MaxSim trên
   **vectors của ảnh** (dùng collection `hwng_photos` nhánh `face`, không phải collection
   persons: người ta cần danh sách ảnh). Prefetch thêm N_face = n refs của các person khớp
   (hoặc 1 query MaxSim trên union refs của ≤ 3 person), fuse RRF với N view text.
3. Tầng 2: trả `person_cos` (MaxSim face) và `matched_by ∈ {text, person, both}`; ngưỡng cho
   nhánh person dùng `t_face` (không so trực tiếp với T_TEXT — khác không gian, quy tắc mục 2).
4. UI: tag "Người: <tên>" trên kết quả `matched_by` có person; link vào `/persons/:id`.

## 12. Rủi ro và cách tránh

1. **Gemma bịa entity** → validation "chỉ từ có trong câu gốc / từ chung", timeout + fallback V0+V1.
2. **Trần 256 tokens** → truncation flag + cảnh báo UI (mục 3.1), không im lặng.
3. **Lấy sai pooler** của text tower → invariant test caption-ảnh (mục 3.3).
4. **RRF cho nhầm tầng** (chấm điểm khác không gian) → quy tắc mục 2: tầng 2 chỉ max-cosine.
5. **T_TEXT bừa** → hybrid α·top1 + switch tắt + calibration (mục 7); ship mặc định "cảnh báo
   đang calibrate".
6. **Cache stale khi scale** → generation là in-process; document giới hạn `replicas: 1`.
7. **int8 làm shift phân bố cosine** → rescore full-precision + fixture float32 vs int8.
8. **Gemma 4B quá chậm trên CPU** → chọn build 3B/2B quantized khi benchmark (mục 5), expander
   là tính năng bật được.

## 13. Trình tự implement

1. Schemas + functions thuần (normalize, stopword, scoring, threshold, cache keys) + tests.
2. `embed_text` + tokenizer init + invariant test + embed cache.
3. `text_query` (N prefetch + RRF + `ef`) + int8 quant trong `ensure_collection` + generation
   counter + result cache.
4. Expander Gemma (load startup, cache, timeout, validation) — chạy song song, có thể bật sau.
5. API route + tests + `.env.example`/README.
6. UI tab + panels + result section + build/tests.
7. Calibration report (mục 7) → chốt default (T_TEXT, α, ef).
8. Phase 2: person branch.

## 14. Definition of done (MVP)

- [ ] Tab “Tìm bằng text” → câu VN → ảnh từ collection hiện tại, 1 gọi Qdrant (N prefetch + RRF).
- [ ] `S(p)=max-cosine` exact trên ≤ candidate_limit; `T_eff` hybrid có switch tắt.
- [ ] Views: V0+V1 luôn (mặc định `expand=false`); Gemma quantized CPU opt-in, cached, có timeout.
- [ ] int8 + rescore + `ef` trong config; bất biến `candidate_limit ≥ K` có test; `ef` có benchmark.
- [ ] Result cache theo generation; person labels không vô hiệu cache.
- [ ] Benchmark tốc độ: base `expand=false` cache-miss không chậm quá ~1.5× so với ảnh→ảnh;
      query lặp (cache hit) rẻ hơn hẳn.
- [ ] Result cache theo generation; person labels không vô hiệu cache.
- [ ] Response fusion-ready (`person_cos`, `matched_by`) cho Phase 2.
- [ ] Calibration report tồn tại trước khi "xong" production; invariant caption test pass.
- [ ] pytest + `tsc -b` + `pnpm build` pass.
