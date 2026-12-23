# Tầng LLM & hệ thống Prompt

## Tầng LLM

### Đường đi của một lời gọi model

```
LlmClient / AgentRunService
  └► IChatClientFactory (OpenAIChatClientFactory) — dựng IChatClient theo AiModel
       │     (SDK OpenAI; riêng endpoint …/publishers/anthropic ⇒ AnthropicVertexChatClient;
       │      endpoint claude-code://… ⇒ ClaudeCodeChatClient — chạy lệnh `claude`, không qua HttpClient)
       ├► HttpClient "direct"  (UseProxy=false)        — cho endpoint localhost
       ├► HttpClient "proxied" (Llm:Proxy — mặc định tắt trong appsettings; proxy dựng ở LlmProxy) — khi ngồi sau proxy công ty
       │     cả hai: Timeout = Infinite (deadline per-call do CancellationToken lo)
       │     + LlmRequestCompatibilityHandler (chèn field "thinking" CHỈ cho DeepSeek API; prompt cache chỉ cho OpenAI chính thức; max_completion_tokens → max_tokens cho mọi endpoint không phải OpenAI/Azure; endpoint khác nhận body chuẩn)
       └► ChatClientBuilder compose ModelCallLoggingChatClient (middleware chung):
             deadline • trần completion-token (MaxOutputTokenResolver + TokenEstimator)
             • map lỗi API/timeout thành LlmCallResult • ghi AgentModelCallLogs • progress
```

- **`ILlmClient.ChatAsync`** — đường chat thuần (BA). **`ChatStructuredAsync<T>`** — xin API ép JSON, tự hạ mức khi endpoint không nhận (xem [Structured output](#structured-output-cho-các-lời-gọi-ba-tự-hạ-mức-không-cấu-hình)).
- **`LlmCost`** tính chi phí = token × đơn giá model; **`ModelPriceBook`** là chỗ TRA đơn giá theo `ModelId` (+ `Endpoint` của log khi có). Cặp này là nguồn duy nhất cho trang Usage, bảng chất lượng và Budget guard. Xem [Cached input](#cached-input-token-prompt-đọc-lại-từ-cache).
- **Không gửi `temperature`** ở bất kỳ lời gọi nào (BA, agent, eval) — model dùng giá trị mặc định của nó. Model reasoning (`gpt-5`, `gpt-6-luna`, o-series…) trả 400 `unsupported_value` với mọi giá trị khác mặc định, nên agent cũng không có trường cấu hình này.
- **`IBudgetGuard`** kiểm tra **trước mỗi lời gọi** (cả agent lẫn BA chat): chạm trần (`Budget:*`) ⇒ từ chối gọi, ném `BudgetExceededException` với lý do.
- **`LlmJson`** — tiện ích bóc JSON từ trả lời văn xuôi (bỏ hàng rào ```` ``` ````, lấy object cân ngoặc) + `JsonSerializerOptions` đọc dùng chung.

### Cached input (token prompt đọc lại từ cache)

Provider tính token prompt **đọc lại từ cache** rẻ hơn hẳn token input thường (OpenAI: ~1/10 — `gpt-5.6-luna` là $0,02 so với $0,20 mỗi triệu token). Đây là **khoản tiết kiệm lớn nhất của app**: riêng prompt nền của BA chat (`requirement-chat.v4.md`, ~19.000 token đếm bằng `o200k_base`) đi lại **nguyên si** ở mọi lượt.

Việc trúng cache là **tự động** và khớp theo **prefix** (prompt từ 1024 token trở lên, tăng theo bậc 128 token) — không có tham số nào để khai "phần này cache đi". Nhưng app **có** gửi hai trường điều khiển, cả hai chỉ cho endpoint OpenAI thật (xem `LlmRequestCompatibilityHandler.PatchPromptCache`):

| Trường | Vì sao phải tự đặt |
|---|---|
| `prompt_cache_retention: "24h"` | Mặc định của OpenAI chỉ giữ cache **5–10 phút** không hoạt động. Một buổi phỏng vấn BA nghỉ lâu hơn thế thường xuyên (người dùng đọc lại tài liệu, đi họp, nghĩ một câu khó), nên để mặc định là trượt cache đúng ở hội thoại dài — nơi prompt đắt nhất. Hằng số ở `OpenAiCompatibility.PromptCacheRetention` |
| `prompt_cache_key` | Gợi ý **định tuyến**: request cùng khóa về cùng backend nên khả năng trúng prefix cao hơn. Đặt theo project (`LlmCacheScope.KeyForProject`) vì mỗi dự án có một prefix tĩnh riêng — prompt nền + tài liệu nguồn của chính nó. Không phải khóa định danh cache: đặt sai chỉ giảm tỉ lệ trúng, không bao giờ cho project này đọc cache của project khác |

Khóa đi từ `ModelCallLoggingChatClient` (chỗ duy nhất cầm `ModelCallLogContext`) xuống tầng HTTP qua `AsyncLocal` — xem `LlmCacheScope`, vì `DelegatingHandler` chỉ nhìn thấy `HttpRequestMessage`, không biết gì về project.

**Prefix chỉ cache được khi thứ đứng trước nó không đổi**, nên THỨ TỰ message của lượt chat BA là một quyết định về chi phí: các khối tĩnh và lớn đứng trước, các khối đổi mỗi lượt (bản đồ bao phủ, điều đã chốt, điểm cần làm rõ) đứng sau. Xem [requirement-flow.md](requirement-flow.md#thứ-tự-message-của-lượt-chat-ba-là-một-quyết-định-về-chi-phí).

Phần **đo và tính đúng** thì như cũ:

| Khâu | Ở đâu |
|---|---|
| Đọc số token cache của một lượt | `ModelCallLoggingChatClient.ApplyTokenCounts` → `UsageDetails.CachedInputTokenCount` (Microsoft.Extensions.AI ánh xạ từ `prompt_tokens_details.cached_tokens`) |
| Lưu lại | `AgentModelCallLog.CachedPromptTokens` |
| Đơn giá | `AiModel.CachedInputPricePerMillionTokens` (màn hình **AI Models**) |
| Quy ra USD | `ModelPriceBook.CostFor(modelId, prompt, cached, completion, endpoint)` → `LlmCost.Usd(..., LlmPrice)` |

Bốn điều dễ hiểu ngược:

- **`CachedPromptTokens` nằm TRONG `PromptTokens`**, không cộng thêm. Chi phí = `(prompt − cached) × giá input + cached × giá cache + completion × giá output`.
- **Đơn giá cache để 0 nghĩa là "chưa khai báo", không phải "miễn phí"** — khi đó phần cache tính theo **giá input đầy đủ** (`LlmPrice.EffectiveCachedInput`). Mọi model đã có trong DB trước khi có cột này đều là 0, nên mặc định này giữ nguyên cách tính cũ thay vì làm mọi báo cáo tụt xuống.
- **Không có ước lượng thay thế.** Endpoint không trả `cached_tokens` ⇒ 0. Cache là chuyện phía provider; đoán ra một con số là bịa ra một khoản giảm giá không có thật.
- **Lượt streaming chỉ có `usage` khi server tự gửi** (OpenAI: `stream_options.include_usage`) — app **không ép** tham số này vì nhiều server OpenAI-compatible từ chối tham số lạ. Không có `usage` thì cả token lẫn cache đều rơi về ước lượng/0. Vì vậy cột Total Tokens ở tab By Model (trang Usage) không hiện dòng `0% cached` khi không có token cache — popover chỉ ghi "No cache read or write reported": hai chuyện "endpoint không báo" và "không lượt nào trúng cache" app không phân biệt được.

`CachedInputWireFormatTests` lái **SDK OpenAI thật** trên một endpoint loopback trả `usage` đúng hình dạng OpenAI: ánh xạ `cached_tokens` → `CachedInputTokenCount` nằm trong hai gói ngoài repo, đổi phiên bản mà ánh xạ hỏng thì số cache im lặng về 0 và chi phí chỉ *đắt hơn* chứ không sai kiểu nổ ra lỗi.

### Đếm token

`TokenEstimator.Estimate` đếm phần **chữ** bằng tokenizer thật — `o200k_base` qua `Microsoft.ML.Tokenizers` (gói `Microsoft.ML.Tokenizers.Data.O200kBase` chở bảng vocab). Đây là bảng mã của dòng GPT-4o/5 và là thứ gần nhất với đa số endpoint OpenAI-compatible mà app trỏ tới.

**Vì sao không còn là heuristic "4 ký tự/token".** Heuristic đó lệch theo **hai chiều** tùy nội dung, nên không một hệ số bù nào sửa được. Đo trên chính loại nội dung app này gửi đi:

| Nội dung | ký tự/token thật | `len/4` so với thật |
|---|---|---|
| Tiếng Việt có dấu (hội thoại BA) | 3,60 | 0,90× (thiếu) |
| Tiếng Anh (tài liệu nguồn Bosch) | 5,88 | **1,47× (thừa)** |
| HTML/JS (`poc-demo.html` trong call log) | 3,40 | 0,84× (thiếu) |
| JSON (payload call log) | 2,93 | 0,73× (thiếu) |

Một prompt chat BA trộn cả bốn loại. Hệ số bù cũ giả định lệch đồng nhất **1,6 lần thiếu**, đúng cho tiếng Việt và sai ngược dấu cho tài liệu nguồn tiếng Anh.

Hai thứ cần biết khi đọc số:

- **BPE gộp chuỗi lặp.** `new string('x', 1000)` ra 125 token (8 ký tự/token), không phải 250. Test nào lấp dữ liệu bằng ký tự lặp sẽ đo ngân sách ở một mật độ production không bao giờ gặp — các fixture ngân sách vì thế lấp bằng câu tiếng Việt thật.
- **Vẫn là ước lượng với model không dùng `o200k`** (DeepSeek, model tự host): bảng mã khác thì số khác. Nhưng nó sai theo **ngôn ngữ** đúng cách thay vì sai một hệ số cố định, và số **thật** vẫn ghi đè ngay khi endpoint trả `usage`.

Nạp bảng vocab là `Lazy` (một lần mỗi tiến trình); sau đó 69.000 ký tự đếm hết 9 ms. Gói dữ liệu vắng mặt lúc chạy ⇒ tự lùi về `len/4` thay vì ném — đếm token chạy trước **mọi** lời gọi model, một gói thiếu ở môi trường lạ không được phép làm chết app.

### Trần token của một prompt (`PromptBudget`)

Trần **không** phải phần trăm của `AiModel.ContextWindow`. Context window là giới hạn **kỹ thuật** (vượt thì lời gọi hỏng); thứ phải canh là giới hạn **kinh tế**.

Với `gpt-5.6-luna`, prompt vượt **272.000 token** bị tính **2x giá input và 1,5x giá output cho TOÀN BỘ request** — một bậc thang, không phải cái dốc: vượt 1 token thì cả prompt đổi giá. Model có context 1.050.000, nên một quy tắc kiểu "tóm tắt khi đạt 40% context window" sẽ đặt trần ở 420.000 — tức **giữ prompt nằm sâu trong vùng giá đôi** rồi mới chịu nén, và càng đổi sang model context lớn thì càng đắt. Đó là lý do trần là số **tuyệt đối**, còn context window chỉ làm **cận trên an toàn** cho model nhỏ.

```
ceiling = min(ContextWindow, 272_000)          // vách giá
usable  = max(ceiling / 2, ceiling - 32_000)   // chừa cho output
trần    = usable                               // không hệ số bù — TokenEstimator đếm thật
```

**Đừng thêm lại hệ số an toàn nào vào đây.** Trần này so **trực tiếp** với vách giá vì `TokenEstimator` đếm bằng tokenizer thật (xem [Đếm token](#đếm-token)). Hệ số `5/8` cũ tồn tại để bù cho giả định "4 ký tự/token", mà giả định đó lệch **hai chiều** tùy nội dung — với khối tài liệu nguồn tiếng Anh nó siết ngân sách xuống còn ~43% mức đáng có, tức cắt mất tài liệu mà BA không có nguồn nào khác.

Trần được chia ba phần bằng nhau cho ba khối co giãn của prompt chat BA — prompt nền cố định, text tài liệu nguồn, hội thoại nguyên văn — để một khối phình không bóp chết hai khối kia:

| Model | `Resolve` | `ConversationTokens` | `SourceTokens` | `ImageTokens` |
|---|---|---|---|---|
| `gpt-5.6-luna` (1.050.000) | 240.000 | 80.000 | 80.000 | 40.000 |
| Model context 128.000 | 96.000 | 32.000 | 32.000 | 16.000 |

> Cửa sổ hội thoại nguyên văn còn bị `ConversationMemoryService.DefaultRecentWindowTokens` kẹp thêm ở **20.000** — ngân sách là cận trên an toàn, không phải mục tiêu phải tiêu cho hết.

Ba chỗ tiêu thụ: `ConversationMemoryService.RecentWindowTokensFor` (cửa sổ hội thoại nguyên văn), `SourceContextBuilder` phần **chữ** (trần **tổng**, cộng dồn trên mọi nguồn — trần mỗi file `SourceContextBuilder.MaxTextCharsPerFile` không chặn được tổng) và `SourceContextBuilder` phần **ảnh** (`ImageTokens`, xem [Token của ảnh](#token-của-ảnh)). Cắt phần chữ nguồn thì **không bao giờ im lặng**: chỗ bị cắt mang đúng câu nói rằng nội dung không được gửi kèm, cùng lý do mà câu ghi chú phần ảnh phải nói thật số ảnh đi kèm.

`ImageTokens` là **một phần sáu** trần chứ không phải một phần ba: hai khối chữ đã lấy trọn 2/3, ảnh ăn vào **nửa** khối còn lại (phần khối đó prompt nền không dùng hết). Nó vẫn là trần **riêng**, không trừ chung vào `SourceTokens` — nhưng lý do đã đổi. Trước kia là vì hai bên đo bằng hai thước khác nhau; nay chữ và ảnh chung một thước, nên lý do còn lại là **sàn bảo đảm**: gộp một quỹ thì một project nhiều tài liệu chữ sẽ ăn hết phần của ảnh, và **cắt ảnh** là thứ mất đi mà BA không tìm lại được ở đâu khác (sơ đồ, ảnh chụp màn hình Excel).

### Token của ảnh

`TokenEstimator` chỉ đo được **chữ**; ảnh đi qua `ChatMessage.Text` là **đúng 0 token**. `TokenEstimator.EstimateImage` bù chỗ đó bằng công thức chia ô mà các provider vision dùng để tính tiền:

```
thu ảnh về vừa khung 2048px  →  thu cạnh NGẮN về 768px (chỉ thu nhỏ, không phóng to)
tokens = 85 + 170 * (số ô 512x512 phủ hết ảnh)
```

Vài mốc: 1024×1024 ⇒ **765**, 1024×1536 ⇒ **1.105**, ảnh chụp màn hình full-width 4096×1536 ⇒ **1.445**, icon 32×32 ⇒ **255**. Kích thước đọc từ **header** file (`ImageDimensions`, tự đọc PNG/JPEG/GIF/WebP/BMP — không kéo thư viện giải mã ảnh nào vào chỉ để lấy hai số nguyên); header lạ hoặc cụt ⇒ `UnknownImageTokens` (= một ảnh vuông 1024px) chứ **không bao giờ 0** — 0 chính là cái lỗi cơ chế này sinh ra để sửa.

Hai nơi dùng con số đó:

| Nơi dùng | Vai trò |
|---|---|
| `ModelCallLoggingChatClient.Begin` | cộng vào `PromptTokens` **ước lượng** của mỗi lời gọi. Sống tới khi provider trả `usage` — số thật ghi đè ngay sau đó (`ApplyTokenCounts`), nên **không** tính hai lần. Endpoint không trả usage thì đây là con số duy nhất đi vào chi phí trang Usage và vào trần output (`MaxOutputTokenResolver`) |
| `SourceContextBuilder` | trần thứ **ba** của phần ảnh, cạnh trần số ảnh và trần dung lượng gói tin — xem [Ảnh đi một lần, chữ đi mãi](requirement-flow.md#tài-liệu-nguồn-ảnh-và-call-log) |

Đây là **ước lượng**, cố ý dùng chung một công thức cho mọi model (từng provider có bảng riêng nhưng cùng bậc độ lớn). Đo trật vài chục phần trăm vẫn hơn đứt việc ghi sổ một lượt 12 ảnh thành 0 token.

### Thêm một model mới

Màn hình **AI Models** → Create: điền `Name`, `Provider`, `ModelId`, `Endpoint` (base URL OpenAI-compatible, endpoint Vertex AI của Claude, hoặc `claude-code://subscription` để chạy qua Claude Code CLI — xem dưới), `ApiKey`, `ContextWindow`, đơn giá input / **cached input** / output (0 nếu tự host — riêng giá cache, 0 nghĩa là chưa khai báo, xem [Cached input](#cached-input-token-prompt-đọc-lại-từ-cache)), cờ **Disable prompt caching** (chỉ Claude trên Vertex — xem [dưới](#claude-trên-vertex-ai-bosch-model-farm-endpoint-2)), và **Reasoning effort** (xem [dưới](#mức-suy-luận-theo-model-reasoning-effort)). Model gán cho agent nào là do màn **Agents** quyết định; model cho một lời gọi phụ dùng chung (vd. lượt trọng tài) là khối **Model theo vai trò** ngay dưới bảng AI Models — xem [Suất model dùng chung](#suất-model-dùng-chung-model-theo-vai-trò). Không cần đụng code.

Cùng một `ModelId` được phép khai báo nhiều lần trên các endpoint khác nhau (vd. một model qua Vertex AI, một qua
gateway khác). Để không chọn nhầm, bảng AI Models có cột **Endpoint** và mọi dropdown chọn model (Agents, Model
theo vai trò, Evals, thử model cho POC) hiện nhãn `ModelId (endpoint rút gọn)` — dựng ở một chỗ duy nhất `AiModel.DisplayLabel`/
`ShortEndpoint`: bỏ scheme và query string, quá 60 ký tự thì còn `host/…/đoạn-path-cuối`; URL đầy đủ ở tooltip.

SDK OpenAI tự nối `/chat/completions` vào sau `Endpoint` và **giữ nguyên query string**, nên endpoint kiểu
Azure OpenAI (gồm gateway nội bộ như Bosch Model Farm) điền như sau:

| Ô | Giá trị |
|---|---|
| `ModelId` | tên deployment, vd. `gpt-6-luna-2026-09-22` |
| `Endpoint` | `https://aoai-farm.bosch-temp.com/api/openai/deployments/gpt-6-luna-2026-09-22?api-version=2025-04-01-preview` — **không** gõ `/chat/completions`; thiếu `?api-version=` là 404 `Resource not found` |
| `ApiKey` | key của gateway — gửi dạng `Authorization: Bearer` |

App nhận loại này theo đường dẫn `/openai/deployments/` (hoặc host `*.openai.azure.com`) và gửi body nguyên
dạng chuẩn: không `thinking`, không hai trường prompt cache — Azure 400 `unknown_parameter` với mọi tham số lạ.

#### Mức suy luận theo model (Reasoning effort)

Dropdown **Reasoning effort** (cột `AiModel.ReasoningEffort`, enum `ReasoningEffortSetting`) là mức suy luận xin cho
**mọi** lời gọi của model đó. `ModelCallLoggingChatClient` dịch nó sang `ChatOptions.Reasoning` (caller tự đặt thì
caller thắng); mỗi client dịch tiếp theo đường của mình:

| Mức | Claude Code CLI | Claude trên Vertex | OpenAI-compatible (SDK) |
|---|---|---|---|
| `Default` | không gửi — CLI tự đi `effort: high` + adaptive thinking | không gửi — Claude 5.x tự bật adaptive thinking | không gửi |
| `None` (Off) | `--effort low` (CLI không tắt được suy luận) | `thinking: {type: disabled}` — chỉ Haiku 5.5 nhận, Sonnet/Opus 5.5 trả 400 | `reasoning_effort: none` |
| `Low` / `Medium` / `High` | `--effort low/medium/high` | `output_config.effort` | `reasoning_effort` |

Vì sao có: token suy luận tính là token **output**. Ca JD Library 2026-11-26 (gói Claude qua CLI): bước Developer
xuất 155k token output cho một bản demo mà vùng nội dung + script thật chỉ ~21k token — phần còn lại là suy luận ở
mức `high` mặc định của CLI. Muốn một agent suy luận ít hơn agent khác (vd. Developer `Medium`, BA giữ mặc định) thì
khai một dòng model thứ hai cùng `ModelId`, khác mức, rồi gán ở màn **Agents**. Hạ mức có thể làm chất lượng giảm —
đo trên call log (cột output token) trước khi hạ tiếp.

#### Claude trên Vertex AI (Bosch Model Farm Endpoint #2)

Claude trên BMF **chỉ** có ở endpoint Vertex AI gốc — không có bản tương thích OpenAI — nên endpoint chứa
đoạn `/publishers/anthropic` được factory giao cho `AnthropicVertexChatClient` thay vì SDK OpenAI:

| Ô | Giá trị |
|---|---|
| `ModelId` | tên model trên Vertex, vd. `claude-haiku-5-5`, `claude-sonnet-5-5`, `claude-opus-4-5@20251101` |
| `Endpoint` | `https://aoai-farm.bosch-temp.com/api/google/v1/publishers/anthropic` — dán nguyên URL có `/models/…:generateContent` từ tài liệu cũng được: mọi thứ sau `/publishers/anthropic` bị bỏ và dựng lại từ `ModelId` |
| `ApiKey` | key của gateway — gửi dạng `Authorization: Bearer` |

Cách client dịch lời gọi:

- URL là `…/models/{ModelId}:streamRawPredict` (stream SSE) hoặc `:rawPredict` (không stream — chỉ nút Test
  Connection), body theo Anthropic Messages với `anthropic_version: vertex-2023-10-16` và `max_tokens` (bắt buộc).
- Message `System` và `ChatOptions.Instructions` (system prompt của agent) gộp vào `system`. Lượt user/assistant
  phải xen kẽ: kết quả tool gộp vào lượt user kế tiếp, lịch sử mở bằng assistant được chèn một lượt user mở đầu.
- Tool: `tools`/`tool_use`/`tool_result`. Lượt không khai tool nào (lượt "chốt kết quả" của agent) mà lịch sử
  có tool thì các lượt gọi tool cũ được kể lại bằng chữ — Anthropic 400 nếu còn block tool mà thiếu `tools`.
- Anthropic **không có `response_format`**: mức `JsonObject`/`JsonSchema` được dịch thành một tool
  `structured_response` mà `input_schema` là schema câu trả lời (`{"type":"object"}` ở mức `JsonObject`), cộng
  `tool_choice` **ép** gọi đúng tool đó — model không còn đường trả văn xuôi, ngang hàng với `json_schema` của
  đường OpenAI. Input của tool được trả về dạng **text** (stream thì từng `input_json_delta` thành một token),
  nên "BA đang gõ" vẫn chạy và mọi tầng trên đọc như model tự viết JSON; `stop_reason: tool_use` của tool này
  đọc là `Stop`. Vì sao phải ép: chỉ dẫn trong system chỉ là ràng buộc mềm — ca thật `claude-haiku-5-5` ở lượt
  BAChat ~75k token trả văn xuôi trần kèm thẻ nội bộ `<reasoning_effort>0</reasoning_effort>` lộ ra cuối câu.
  Lượt có tool **thật** (vòng lặp agent) không ép được, nên lùi về đoạn chỉ dẫn "chỉ trả JSON (theo schema …)"
  sau prompt nền trong `system`. Call log ghi `tools`/`tool_choice` và đoạn chỉ dẫn ở
  `_structured_output_instruction` thay cho `response_format`.
- **Model không nhận ép tool.** Claude đời mới (vd. `claude-sonnet-5-5`, `claude-opus-5-5`) trả 400
  *"tool_choice: type "tool" and "any" are not supported for this model."*; `claude-haiku-5-5` vẫn nhận. Client
  không giữ danh sách tên model: gặp đúng lỗi đó trên một request có ép tool thì gửi lại một lần với
  `tool_choice: {"type":"auto","disable_parallel_tool_use":true}` và nhớ cặp (endpoint, model) trong process để
  các lượt sau gửi sẵn (`AnthropicVertexChatClient.AcceptsForcedToolChoice`). Tool `structured_response` vẫn
  được khai và system vẫn dặn gọi nó — chỉ mất bảo đảm cứng. Vì không bị ép nên model có thể viết lời dẫn trước
  khi gọi tool: chữ đó bị bỏ (stream thì giữ lại chứ không phát; model không gọi tool thì mới phát ra ở cuối
  như câu trả lời văn xuôi, parser của caller đỡ). Call log của lượt **đầu tiên** gặp lỗi vẫn ghi
  `tool_choice: tool` dù request thành công đi bằng `auto`; từ lượt sau ghi `auto`.
- Prompt cache phải xin tường minh, và chỉ khớp ở **ranh giới khối**. Mỗi message `system` đi thành **một khối
  riêng** (không ghép thành một chuỗi), `cache_control: ephemeral` đặt trên các khối mà caller đánh dấu là chỗ
  kết thúc phần tĩnh (`PromptCacheHint.AsCacheBreakpoint`, tối đa 3) và trên block cuối hội thoại — trần 4 điểm
  của Anthropic. Caller không đánh dấu thì client đặt ở khối system đầu và cuối. Lý do: bản trước ghép mọi khối
  system làm một với một điểm cache ở cuối, mà cuối lượt chat BA là bản đồ bao phủ (đổi mỗi lượt), nên prefix
  không bao giờ trùng giữa hai lượt — log BAChat 2026-11-20: 96.843 token prompt, cached 0. Dấu nằm trong
  `ChatMessage.AdditionalProperties` và không lên dây ở đường OpenAI (`StructuredOutputWireFormatTests`).
  `input_tokens` của Anthropic không gồm phần cache, nên token prompt ghi sổ = `input` + `cache_read` +
  `cache_creation`, trong đó `cache_read` là cached input. Phần ghi cache (Anthropic tính 1,25× giá input) được
  tính theo giá input thường. Phần ghi đi qua `UsageDetails.AdditionalCounts["CacheCreationInputTokens"]`
  (`AnthropicVertexChatClient.CacheCreationInputTokensKey`) và được call log ghi vào cột `CacheWritePromptTokens`
  (phần đọc ở `CachedPromptTokens`). Client còn ghi một dòng Information mỗi lời gọi
  (`Claude prompt cache (<model>): X read, Y written, Z uncached of N prompt tokens`) để đọc liền nhiều lượt.
  Đọc nó khi tỉ lệ trúng về 0: lượt nào cũng **ghi**
  mà lượt sau không **đọc** lại ⇒ prefix đúng nhưng gateway rải request qua nhiều backend (cache Vertex sống theo
  region) — phải xử lý ở gateway, không ở app; **không ghi** gì ⇒ `cache_control` không tới được Anthropic.
- **Tắt prompt cache theo model** (checkbox **Disable prompt caching** ở màn AI Models, cột
  `AiModel.DisablePromptCache`, mặc định tắt cờ = vẫn xin). Bật cờ thì request không mang `cache_control` nào —
  kể cả dấu `PromptCacheHint.AsCacheBreakpoint` của caller — nên không token nào bị tính giá ghi. Dùng khi log
  ở trên cứ "0 read, N written": ghi cache tốn 1,25× giá input, đọc lại ~0,1×, nên tỉ lệ trúng dưới ~22% là xin
  cache **lỗ** (gateway `aoai-farm.bosch-temp.com` 2026-11-26: 0/77 lượt sonnet trúng). Call log ghi
  `_prompt_cache` true/false. Đường OpenAI không đọc cờ này: OpenAI tự cache và phần ghi không tốn thêm.
- **Sticky session của Bosch Model Farm** (checkbox **Sticky session routing**, cột `AiModel.StickySessionRouting`,
  mặc định tắt). BMF chia request round-robin qua nhiều backend nên cache gần như không bao giờ đọc lại được;
  header `x-bmf-sticky-session-instance: 01|02` (`AnthropicVertexChatClient.StickySessionHeader`) ghim về một trong
  hai backend cố định — đúng hai giá trị đó, kể cả `1`/`2` là rơi về round-robin. App **không** ghim cả model vào
  một instance mà chọn theo project: `StickySessionInstance` băm SHA-256 khóa `LlmCacheScope.KeyForProject` ra
  `01`/`02`, nên mọi lời gọi của một project về cùng một backend (đủ để prefix của nó đọc lại) còn các project
  khác nhau rải ra cả hai — BMF cảnh báo instance bị ghim dễ dính 429 hơn. Lời gọi không có project (Test
  Connection) đi `01`. Call log ghi `_sticky_session_instance`. Hai cờ độc lập nhưng đi theo cặp: bật sticky thì
  để **Disable prompt caching** trống; không bật được sticky thì tắt cache (BMF khuyến nghị đúng như vậy).
  Tính năng BMF đang thử nghiệm và có thể bị gỡ — khi đó log cache sẽ quay lại "0 read, N written".
- **Input của tool stream ngay** (`eager_input_streaming: true` trên mọi tool của lời gọi stream, kể cả
  `structured_response`). Mặc định Anthropic gom trọn từng tham số tool rồi mới phát `input_json_delta`; tham số
  là cả một file (`SetPocContent` mang trọn khung POC ~20–45k token ở lượt Developer đầu tiên) thì luồng SSE im
  lặng suốt lúc model viết, và gateway Model Farm cắt ở ~300s — thường trước cả header (call log: lỗi
  `ResponseEnded` sau ~308s, completion vài chục token). Lượt BA cùng độ dài không bị vì câu trả lời nhiều field
  nhỏ nên byte vẫn chảy. Bật trường này thì API không kiểm JSON của input nữa: JSON hỏng thành đối số rỗng
  (`ParseArguments`), `InvokerBackedAIFunction` từ chối chạy tool thiếu đối số bắt buộc và báo model gọi lại.
  Endpoint trả 400 nêu tên trường ⇒ gửi lại một lần không kèm và nhớ cặp (endpoint, model) trong process
  (`AcceptsEagerInputStreaming`), như ca `tool_choice` ở trên; call log ghi `_eager_input_streaming` true/false.
- Gửi qua `ClientPipeline` với cùng HttpClient đặt tên (proxy) và `LlmRetryPolicy`; lỗi HTTP ra
  `ClientResultException` kèm body lỗi, nên call log và modal Test Connection hiện mã lỗi như đường OpenAI.

#### Claude qua Claude Code CLI (gói Claude Pro/Max, chỉ cho máy cá nhân)

Gói Claude Pro/Max **không** kèm API key, nhưng dùng được qua chính Claude Code CLI (`claude`) đã đăng nhập
trên máy đang chạy app. Endpoint có scheme `claude-code` được factory giao cho `ClaudeCodeChatClient`: mỗi
lời gọi model là một lần chạy `claude -p`, app không cầm credential nào.

| Ô | Giá trị |
|---|---|
| `ModelId` | tên model hoặc alias mà `claude --model` nhận, vd. `claude-sonnet-5-5`, `claude-haiku-5-5`, `claude-opus-5-5` |
| `Endpoint` | `claude-code://subscription` |
| `ApiKey` | không dùng — form bắt buộc nhập nên gõ giá trị bất kỳ |
| Đơn giá | 0 nếu không muốn tính vào Budget; điền giá API nếu muốn trang Usage hiện chi phí quy đổi |

**Điều kiện & giới hạn.** Máy chạy app phải cài Claude Code và đã chạy `claude` một lần để đăng nhập (bản
đi kèm extension VS Code cũng được — app tự tìm, xem `ClaudeCodeCli.FindBinary`; chỗ khác thì khai
`Llm:ClaudeCode:BinaryPath`). Bản cài bằng npm trên Windows chỉ đặt `claude.cmd` lên PATH, mà đối số đi qua cmd.exe
thì `--json-schema` thành JSON vỡ; app tự chạy `claude.exe` nằm sau file đó (`ClaudeCodeCli.NativeBinaryBehind`), kể cả khi
`BinaryPath` trỏ vào `claude.cmd`. Lời gọi ăn vào hạn mức của gói: hết hạn mức thì lời gọi lỗi với thông báo của
CLI. Đây là đường cho **người phát triển chạy app trên máy mình** — bản triển khai cho nhiều người dùng phải
dùng API key hoặc gateway, vì gói cá nhân không được chia cho người khác dùng.

**Proxy.** CLI tự kết nối ra Anthropic, không đi qua HttpClient của app, nên HttpClient-proxy của `Llm:Proxy` **không** áp cho nó:
nó chỉ thừa hưởng biến môi trường của tiến trình app. Ở mạng công ty, `HTTPS_PROXY` của máy thường trỏ thẳng
proxy đòi NTLM/Kerberos mà CLI không tự xác thực được ⇒ Test Connection báo `ERR_PROXY_TUNNEL`, trong khi
extension Claude Code trong VS Code vẫn chạy (VS Code với `http.proxySupport` tự xác thực proxy hộ extension).
Cách gọn nhất là cho cả app lẫn CLI đi qua relay px/CNTLM local (relay tự xác thực NTLM/Kerberos hộ):
khi `Llm:Proxy:Enabled = true` và `UseDefaultCredentials = false`, app tự đặt `HTTPS_PROXY`/`HTTP_PROXY` của
CLI theo `Llm:Proxy:Address`:

```json
"Proxy": { "Enabled": true, "Address": "http://127.0.0.1:3128", "UseDefaultCredentials": false, "BypassList": [ ".bosch.com" ] }
```

`UseDefaultCredentials = true` (Address là proxy công ty trực tiếp) thì KHÔNG truyền — CLI không trả lời được
407. Cần khác đi thì khai biến đặt đè ở `Llm:ClaudeCode:Environment`; mục ở đó luôn thắng.

`ClaudeCodeCli.ApplyEnvironment` gỡ cả biến trùng tên khác hoa thường (`https_proxy`), giá trị rỗng là gỡ hẳn
biến. Lỗi proxy của CLI tới `ModelConnectionTester` chỉ dưới dạng chữ, nên nó nhận theo chữ "proxy" và chỉ về
mục này thay vì gợi ý `Llm:Proxy:UseDefaultCredentials` (vô nghĩa với CLI). Không dùng
`--setting-sources user` để lấy khối `env` của `~/.claude/settings.json`: làm vậy là nạp cả hook/plugin của
người dùng vào lời gọi của app.

CLI chỉ là **đường gọi model**: tool có sẵn của Claude Code bị tắt (`--tools ""`), system prompt của nó bị
thay bằng prompt của app (`--system-prompt-file`), không nạp settings/skill/MCP (`--setting-sources ""`,
`--strict-mcp-config`, `--disable-slash-commands`), không lưu phiên, cwd là một thư mục tạm. Vòng lặp agent,
tool registry, chính sách tool, cổng duyệt và call log vẫn là của app. Cách client dịch lời gọi:

- CLI in ra đúng sự kiện Anthropic Messages (bọc trong `stream_event`), nên phần đọc stream và cách tính
  token dùng lại `AnthropicVertexChatClient.StreamState`.
- Lời gọi **không có tool** (BA chat, structured output) là một phiên CLI mới nhận **một** lượt user
  (`--input-format stream-json`). Hội thoại chỉ có một lượt user thì đưa nguyên văn; có lịch sử thì kể lại thành
  bản ghi `<turn role="user|assistant|tool">` trong lượt đó, ảnh/PDF vẫn đi kèm dạng block.
  CLI không nhận dấu `PromptCacheHint.AsCacheBreakpoint` mà tự đặt `cache_control` ở **cuối system prompt** và
  cuối lượt user, nên các message system đứng **sau** điểm cache cuối (phần đổi mỗi lượt — bản đồ bao phủ,
  điểm cần làm rõ của BA chat) được dời xuống đầu lượt user trong khối `<turn_context>`
  (`ClaudeCodeChatClient.TurnSystem`); system prompt chỉ còn phần tĩnh và lượt sau đọc lại được. Ghép cả phần
  đổi vào system thì system không bao giờ trùng giữa hai lượt — ca Maintenance CMMS 2026-12-04: BAChat qua
  Vertex đọc cache 48–74k token/lượt, chuyển sang CLI chỉ còn 910 token/lượt trên ~90k. Không message nào
  mang dấu thì mọi thứ ở lại system như cũ; lượt có tool (phiên giữ sống) không tách.
- Lời gọi **có tool** (vòng lặp agent) chạy trên một **phiên giữ sống**: tiến trình `claude` không đóng stdin
  sau lượt, mỗi bước sau là một dòng stdin mới chỉ chở phần đứng sau lượt assistant cuối (kết quả tool, lời
  nhắc), nên hội thoại là các lượt THẬT trong CLI. Lý do là prompt cache: đo thật qua CLI, cache của Anthropic
  chỉ đọc lại được ở **cuối một message** — cùng điểm cache, thêm một block phía sau trong cùng message là
  trượt — nên lịch sử nhồi vào một lượt user thì bước sau không bao giờ đọc lại được bước trước (ca JD Library
  2026-11-26: bước Developer ghi cache 467k / đọc 31k token, hết hạn mức gói 5 giờ giữa bước 7). Đo lại qua
  đúng `ClaudeCodeChatClient` + `FunctionInvokingChatClient`, 4 bước: đọc cache 0 → 9,9k → 19,3k → 28,5k, mỗi
  bước chỉ ghi phần mới (~9k). Khớp phiên bằng dấu vân tay (`ClaudeCodeChatClient.SessionKey`: đối số +
  system nền + bản ghi tới hết lượt assistant vừa trả lời); không khớp (app khởi động lại, phiên quá hạn,
  lịch sử bị đổi) ⇒ phiên mới, kể lại bằng bản ghi như trên — chậm hơn, không bao giờ sai. Phiên chỉ được cất
  lại khi lượt kết thúc bằng lời gọi tool; kho `ClaudeCodeSessionPool` đóng phiên ngồi chờ quá 15 phút hoặc
  vượt 6 phiên, và đóng hết khi app thoát.
- Môi trường của tiến trình `claude` bỏ các biến mà một phiên Claude Code đang chạy đặt cho tiến trình con
  (`ClaudeCodeCli.InheritedSessionVariables`) trước khi áp `Llm:ClaudeCode:Environment`. App khởi động từ bên
  trong Claude Code (terminal của phiên, skill verify) mà để lọt `CLAUDE_CODE_ENTRYPOINT`/`CLAUDE_AGENT_SDK_VERSION`
  thì **mỗi** lời gọi kéo theo một request "đặt tên phiên" chở lại toàn bộ nội dung lượt đó — gấp đôi token
  đầu vào và không hiện trong call log; `CLAUDE_EFFORT` thì đổi mức suy luận theo phiên cha. Danh sách đóng,
  không gỡ cả nhóm `CLAUDE*` — `CLAUDE_CONFIG_DIR`, `CLAUDE_CODE_GIT_BASH_PATH` là cấu hình thật của máy.
- CLI không nhận khai báo tool từ bên ngoài, nên tool của agent đi theo **giao thức chữ**: danh sách tool
  (tên, mô tả, `input_schema`) nằm trong system prompt, model gọi bằng khối
  `<tool_call>{"name":…,"arguments":{…}}</tool_call>` ở cuối lượt, client dịch từng khối thành
  `FunctionCallContent` cho `FunctionInvokingChatClient` chạy như thường. Lượt có tool thì chữ được giữ tới
  cuối lượt rồi mới tách (không phát từng token — nếu không UI hiện nguyên khối JSON). JSON của khối được đọc
  bằng parser thật từ sau thẻ mở, nên nội dung file chứa chữ `</tool_call>` hay model quên thẻ đóng không làm
  lệch; khối hỏng (cụt vì hết token) vẫn thành một lời gọi rỗng tham số để rào chắn của tool báo lỗi về và
  model tự gọi lại. Đây là ràng buộc **mềm** hơn tool gốc của API — đổi lại không cần API key. Vì mềm nên
  parser nhận thêm dạng XML `<invoke name="…"><parameter name="…">…</parameter></invoke>`: khi tham số là
  hàng chục KB HTML/JS (bước POC), model hay bỏ JSON để viết dạng này, và nếu không nhận thì cả lượt thành
  lời văn — không tool nào chạy, agent dừng sau đúng một lời gọi model. Tham số XML là chữ thô: cái nào
  schema của tool khai `string` thì giữ nguyên văn, loại khác (mảng, bool…) đọc như JSON.
- Structured output: `--json-schema` (mức `JsonObject` gửi `{"type":"object"}`); CLI tự ép model gọi tool
  `StructuredOutput` và input của tool đó được trả về dạng text, như tool `structured_response` ở đường Vertex.
  Lượt có tool thật thì không ép, parser tay của caller là lưới đỡ.
- CLI báo lỗi (`result.is_error`: sai tên model, chưa đăng nhập, hết hạn mức) hoặc thoát mã khác 0 ⇒ lời gọi
  hỏng với nguyên văn thông báo của CLI, kể cả khi CLI thoát trước lúc app kịp đưa đầu vào. Hủy/deadline ⇒ giết cả cây tiến trình.
- Bản xem trước request trong call log vẫn vẽ theo dạng OpenAI — với model loại này nó chỉ đúng phần nội
  dung (messages, tool), không phải thứ thật sự đi trên dây.

Trường `"thinking": {"type":"disabled"}` (tắt suy luận) đi theo **danh sách cho phép**
(`OpenAiCompatibility.AcceptsThinkingField`) — hiện chỉ `*.deepseek.com`. Endpoint lạ (Vertex AI, gateway công
ty, vLLM, LM Studio) nhận body chuẩn: đoán sai theo hướng này chỉ tốn thêm ít token suy luận, còn chèn nhầm là
400 cho mọi lời gọi. Nhà cung cấp mới nhận trường này ⇒ thêm host vào hàm đó.

**Tên trường trần output.** SDK OpenAI 2.x gửi trần output dưới tên `max_completion_tokens` — tên chỉ OpenAI
thật và kiểu Azure hiểu (model reasoning của chúng còn 400 với `max_tokens`). DeepSeek (API gốc lẫn qua
gateway), vLLM, Ollama, LM Studio, Vertex… chỉ đọc `max_tokens` và **lặng lẽ bỏ qua** tên kia, nên trần app tự
tính không tới nơi và model dừng ở trần mặc định của server — ca thật: mọi lượt `deepseek-v4-flash` cụt đúng
8.192 token với `finish_reason=length` dù app xin nhiều hơn (vd 16.000), bắt phải gọi viết tiếp gấp đôi. Vì vậy
handler **đổi tên** `max_completion_tokens` → `max_tokens` cho mọi endpoint trừ OpenAI/Azure
(`OpenAiCompatibility.UsesLegacyMaxTokens`) — đổi chứ không gửi cả hai, vì vài server 400 khi có đồng thời hai
trường. Call log ghi đúng tên đã đi ra.

**`reasoning_effort` với tool.** Model reasoning của OpenAI (vd `gpt-6-luna`) trên `/v1/chat/completions` trả
400 *"Function tools with reasoning_effort are not supported … set reasoning_effort to 'none'"* với MỌI request
có tool, kể cả khi app không gửi trường đó (mặc định của model không phải `none`) — agent loop không chạy được
bước nào. Handler nhận đúng lỗi đó (thông điệp nhắc cả `reasoning_effort` lẫn `tools`) trên một request CÓ
`tools`, gửi lại một lần với `reasoning_effort: "none"` và nhớ cặp (URL, model) trong process để các lượt sau
gửi sẵn. Đánh đổi: lượt có tool của model đó không còn suy luận ẩn. Lượt không có tool không bị đụng.

Modal Add/Edit có nút **Test Connection**: gọi thử một request chat cực nhỏ (prompt `"ping"`, chặn ở 100 token đầu ra — không thấp hơn, vì model reasoning tiêu hết token vào suy nghĩ và OpenAI trả 400 "max_tokens or model output limit was reached") tới endpoint đang gõ và hiện ngay kết quả (OK + thời gian phản hồi, hoặc lỗi kèm status/nguyên nhân) — không cần lưu model rồi đi chạy agent mới biết cấu hình sai. Lời gọi thử KHÔNG ghi call log, không tính vào budget; trên form Edit để trống `ApiKey` thì nó dùng key đã lưu. Deadline riêng: `Llm:TestConnectionTimeoutSeconds` (mặc định 30s). Phần chi tiết lỗi giữ tới 4000 ký tự (khung cuộn, kéo giãn được); body lỗi dạng trang HTML (gateway/WAF trả 403 kiểu trang web) được bỏ `<style>`/`<script>`/thẻ để còn lại chữ đọc được (`LlmExceptionDetail.ToReadableText`).

Modal **Edit** có thêm nút **Test Prompt Caching** (`TestAiModelPromptCacheUseCase` → `PromptCacheTester`): ba
request giống hệt nhau, mỗi request một prefix tĩnh ~6k token (vượt ngưỡng cache tối thiểu 512–4096 token của mọi
model; ba lượt dưới ~20k token input) đánh dấu `AsCacheBreakpoint`, rồi in từng lượt *prompt · đọc · ghi · ms* và
một kết luận: **works** (lượt 2–3 đều đọc), **intermittent** (lúc trúng lúc trượt — round-robin, bật sticky
session), **written but not read** (gateway không trả cache về — bật sticky hoặc tắt cache), **not written**,
**no hits** (OpenAI không báo phần ghi nên không phân biệt được nguyên nhân), **disabled for this model**. Ba lượt
chứ không hai vì không có sticky thì một lượt trúng có thể chỉ là may. Prefix mở bằng một nonce mới mỗi lần bấm
nên lượt 1 luôn là một lần ghi sạch. Theo cờ **đang có trên form** (Disable prompt caching / Sticky session
routing, chưa lưu cũng được) — cùng luật ApiKey với Test Connection (`AiModelTestProbe`). Khóa định tuyến cố định
`ico-cache-test` nên với sticky session chỉ thử **một** instance (dòng chi tiết in instance đó); project thật được
chia ra cả `01` lẫn `02`. Không ghi call log, không tính budget. Pass chỉ chứng minh cache chạy *lúc này* — cache
Anthropic sống ~5 phút.

Lời gọi thử đi đúng đường dây thật, **kể cả khâu chọn proxy** — nên khi bật `Llm:Proxy` mà proxy chết thì lỗi hiện ra không phải lỗi của endpoint. `ModelConnectionTester` tách riêng hai trường hợp đó, vì triệu chứng giống hệt nhau còn việc phải làm thì ngược nhau:

| Lỗi | Câu hiện trong modal |
|---|---|
| Proxy từ chối mở tunnel (503/407) — nhận theo `HttpRequestError.ProxyTunnelError`, dò cả cây exception vì nó nằm dưới lớp bọc retry | gọi tên proxy và nói endpoint có thể vẫn khỏe (kèm gợi ý `Llm:Proxy:Enabled=false`) |
| Lỗi kết nối trơ (proxy tắt hẳn thì không phân biệt được với endpoint chết) | câu "kiểm tra endpoint" như cũ, **cộng** một dòng nói request này đi qua proxy nào |
| Endpoint local, hoặc proxy đang tắt | câu "kiểm tra endpoint" trần — không nhắc proxy, vì nhắc là chỉ sai chỗ |

Luật "endpoint nào đi thẳng, endpoint nào qua proxy" chỉ được viết một lần ở `OpenAIChatClientFactory.IsLocalEndpoint` và cả hai bên cùng hỏi nó.

### Suất model dùng chung (model theo vai trò)

Một số lời gọi **phụ** — chỉ phán, đầu ra vài chục token, chạy ở mọi lượt — đáng thử trên một model rẻ hơn model
của agent gọi chúng. Cấu hình đó không thuộc agent nào, nên nó là một **suất model** (`ModelSlot`, hiện có
`Judge`) gán ở khối **Model theo vai trò** của màn AI Models (`ModelsController.UpdateSlot`, quyền `ModelsEdit`),
lưu ở bảng `ModelSlotAssignments` (một dòng mỗi suất — [data-model.md](data-model.md#nhóm-lõi-project--agent)).

| Luật | Vì sao |
|---|---|
| Suất **chưa khai** ⇒ lời gọi chạy **model của agent gọi nó** | Không có "model mặc định toàn hệ thống" nào để phải chọn bừa lúc seed |
| Model của suất **đã tắt** ở AI Models ⇒ `ModelSlotResolver.FindAsync` trả `null`, lời gọi lùi về model của agent | Không gọi một model mà quản trị viên đã chủ ý ngưng dùng. Màn AI Models ghi rõ suất đang lùi |
| Xoá model đang gán ⇒ dòng suất đi theo (FK `Cascade`) | Suất không chặn việc xoá model như model của agent |
| **Lời gọi nào được xin suất là quyết định ở điểm gọi trong code**, kèm lý do | Model rẻ dùng được hay không là chuyện của **từng phán quyết**, đo bằng [kiểm toán trọng tài](supporting-features.md#kiểm-toán-trọng-tài) theo `Purpose`. Không phải chỗ đặt file prompt hay một cấu hình chung quyết định |
| Call log vẫn ghi dưới **agent gọi**, `Purpose` không đổi | Chi phí buổi phỏng vấn vẫn tính cho BA ở màn Usage; kiểm toán đọc liền mạch qua lúc đổi model |

Điểm gọi hiện có: `InterviewJudge` cho **chỉ** `BATurnSignalJudge` xin suất `Judge`; `BATurnJudge` và
`BACoverageQuestionJudge` luôn chạy model BA — lý do ở [requirement-flow.md](requirement-flow.md#lượt-trọng-tài-interviewjudge).
Thêm một suất = một giá trị `ModelSlot` (lưu chuỗi ⇒ không đổi tên giá trị cũ) + dòng mô tả "đang dùng cho" trong
`SlotHint` của `Views/Models/Index.cshtml` + gọi `ModelSlotResolver.FindAsync(slot) ?? modelCủaAgent` ở điểm gọi.
Màn AI Models tự liệt kê mọi giá trị enum.

### Đi qua proxy công ty

`LlmProxy.Create` là chỗ duy nhất biến cấu hình `Llm:Proxy` thành `IWebProxy` cho HttpClient "proxied". Hai lựa chọn triển khai, cả hai đều hợp lệ:

- **Qua relay local** (px/CNTLM ở `127.0.0.1:3128`): relay tự xác thực lên proxy công ty, app không gửi credential nào. Đây là mặc định — `UseDefaultCredentials` để `false`.
- **Trỏ thẳng vào proxy công ty**: đặt `Address` là proxy thật và bật `Llm:Proxy:UseDefaultCredentials` để app trả lời `407 Proxy Authentication Required` bằng tài khoản Windows đang chạy app (Negotiate/Kerberos hoặc NTLM). Bỏ được relay, đổi lại chỉ chạy trên Windows và nếu app chạy như service thì **tài khoản service** phải có quyền qua proxy — `LocalSystem` thường không có.

`Llm:Proxy:BypassList` khai các host đi thẳng (host đầy đủ, hoặc hậu tố kiểu `.bosch.com`). Cần thiết vì proxy công ty thường từ chối chính các đích nội bộ: không khai thì bật proxy đồng nghĩa với việc mọi model tự host trong mạng nội bộ chết theo. Đây **không phải regex** dù `WebProxy.BypassList` nhận regex — `LlmProxy` escape rồi tự neo hai đầu, nếu không thì dấu chấm trong `.bosch.com` sẽ khớp cả `evil-bosch.com` và lỗi kiểu đó không ai phát hiện ra (lời gọi vẫn chạy, chỉ là đi sai đường).

### Structured output cho các lời gọi BA (tự hạ mức, không cấu hình)
Các lời gọi của BA trả JSON (soạn 5 tài liệu, cổng kiểm tra đầy đủ, gợi ý chat) xin API ép định dạng JSON
thay vì chỉ nhắc model trả JSON rồi parse văn xuôi. `ILlmClient.ChatStructuredAsync<T>` lo việc này.

**Không có ô cấu hình nào** — màn AI Models không hỏi gì về structured output. Mọi model mở đầu ở mức chặt
nhất, endpoint từ chối thì `LlmClient` tự hạ một bậc. Ba mức là ba **tầng năng lực khác nhau**, không phải cờ
bật/tắt — DeepSeek nhận `json_object` nhưng trả 400 *"This response_format type is unavailable now"* với
`json_schema`:

| Mức (`ResponseFormatLevel`) | Gửi đi | Ai dừng ở đây |
|---|---|---|
| `JsonSchema` (mở đầu) | schema sinh từ `T` (`ChatResponseFormat.ForJsonSchema<T>()`) | OpenAI/Azure OpenAI; Claude trên Vertex (dịch thành tool ép gọi, xem trên); Claude Code CLI (`--json-schema`) |
| `JsonObject` | `{"type":"json_object"}` | DeepSeek, đa số server OpenAI-compatible |
| `None` | không gửi `response_format` | server local/model lạ |

Gặp 400 nêu `response_format` (`EndpointQuirks.RejectedResponseFormat`) ⇒ hạ một bậc, gửi lại ngay trong cùng
lượt, và **nhớ** mức mới theo cặp (endpoint, model) trong process (`ResponseFormatLevels`, cùng khuôn với
`AnthropicVertexChatClient.AcceptsForcedToolChoice`). Nên DeepSeek chỉ tốn thêm một round-trip ở lượt structured
đầu tiên sau mỗi lần khởi động app; mức đã hạ không bao giờ tự nâng lại cho tới khi restart.

**Mọi mức đều stream**, nên `onToken` ("BA đang gõ") chạy ở cả ba. `JsonSchema` cố ý **không** dùng round-trip
`GetResponseAsync<T>` dù tiện hơn: lời gọi không stream giữ kết nối **im lặng — chưa có cả header** — suốt lúc
model suy nghĩ và sinh, nên gateway/proxy đứng trước endpoint (Azure OpenAI farm, APIM,
proxy công ty) cắt nó sau ~30s với `HttpIOException: The response ended prematurely`, SDK thử lại 4 lần ra 4
lần chờ y hệt, trong khi "Test Connection" vẫn xanh vì request `"ping"` xong trước ngưỡng cắt. Stream thì
header về ngay và token chảy đều — **với điều kiện** gateway chịu chuyển tiếp stream; gateway nào giữ cả phản
hồi tới khi model trả lời xong thì vẫn cắt, xem [operations.md](operations.md#troubleshooting--lỗi-thường-gặp).
Schema gửi đi giống hệt schema `GetResponseAsync<T>` sinh ra.

**Thử lại ở tầng SDK** (`LlmRetryPolicy`, gắn trong `OpenAIChatClientFactory` và `AnthropicVertexChatClient`): như
mặc định của SDK (3 lần thử lại, backoff mũ), trừ ca một lần thử hỏng **sau ≥ 10s** chờ — hoặc lỗi tầng truyền tải
(đóng/reset kết nối, timeout socket — `LlmExceptionDetail.IsTransportFailure`), hoặc mã HTTP `408`/`5xx`. Đó là
ngưỡng timeout cố định của gateway, thử lại chỉ nhân thời gian chờ lên 4. Gateway cắt theo cả hai kiểu: proxy công
ty/px nhận cú đóng kết nối của upstream rồi trả **504/503 của chính nó**, nên chỉ chặn ca đứt kết nối là để lọt kiểu
thứ hai — SDK thử lại trong im lặng và cộng dồn vào **một** dòng call log (ca thật 2026-11-26: Developer bước 1 ghi
748s cho 22k token, ~29 token/s so với ~150 thường lệ — khớp hai lần thử ~300s bị nuốt). Cùng lỗi đó mà tới ngay
(kết nối keep-alive cũ trong pool, 503 quá tải trả tức thì) thì vẫn được thử lại; `429` luôn để SDK lo
(`Retry-After`). Thông báo lỗi tách hai ca: cắt **trước khi có header** (gateway giữ cả phản hồi — stream hay bỏ
`response_format` đều vô ích) và cắt **giữa luồng stream** (gateway chặn theo tổng thời lượng).

Khi chỉ có **một** lần thử (đúng ca cắt chậm ở trên), transport của System.ClientModel ném thẳng
`ClientResultException` **không có response** (`Status` = 0) bọc lỗi mạng. `ModelCallLoggingChatClient.FailAsync`
chỉ coi `ClientResultException { Status: > 0 }` là "endpoint trả lỗi HTTP"; Status 0 rơi xuống nhánh lỗi truyền
tải để in chuỗi nguyên nhân thật và câu chỉ đường — trước đây bong bóng ghi `API error: 0`, trông như endpoint
từ chối request (ca thật 2026-12-01: Developer bước 1, `claude-sonnet-5-5`, đứt sau 581s với `IOException:
Received an unexpected EOF`).

Mỗi lần thử hỏng ghi một dòng **Warning** (category `ICOGenerator.Services.Llm.LlmRetryPolicy`, lên màn System Logs):
host, lần thử thứ mấy, chờ bao lâu, mã HTTP hoặc chuỗi nguyên nhân, có thử lại không. Thành công ở lần thử thứ hai
trở đi, hoặc lời gọi stream có header sau ≥ 10s (upstream đang xếp hàng), ghi Information vào file log. Nhờ vậy
`DurationMs` lớn bất thường trong call log đọc được là "nhiều lần thử" hay "một lần thử chậm".

Deadline của một lời gọi chỉ có **một**: `Llm:RequestTimeoutSeconds` tính trên tổng thời lượng — không có ngưỡng
"stream im lặng quá lâu", nên một stream treo giữa chừng đốt trọn deadline đó (ca thật 2026-12-04: Developer bước
1, `claude-sonnet-5-5`, chết ở đúng 1800s, chạy lại 140s là xong). Để chọn ngưỡng đó bằng số đo chứ không đoán,
mọi lời gọi **streaming** ghi nhịp stream vào call log (`StreamTiming`): `FirstByteMs` — bao lâu mới có dữ liệu đầu
tiên — và `MaxStreamGapMs` — khoảng lặng dài nhất giữa hai lần nhận, gồm cả khoảng từ lần nhận cuối tới lúc lời gọi
kết thúc (lượt chết vì treo thì chính khoảng cuối là thủ phạm). Không nhận được byte nào ⇒ `FirstByteMs` null còn
`MaxStreamGapMs` = cả lời gọi; lời gọi không stream thì cả hai null. Đường Claude-trên-Vertex đánh dấu từng **dòng
SSE**, kể cả `ping` và dòng trống — Claude mặc định không stream chữ của phần thinking (`display: omitted`), nên lúc
model nghĩ lâu thì ping là thứ duy nhất chứng minh đường truyền còn sống, và một ngưỡng tính theo update sẽ cắt nhầm
lượt đó. Đường OpenAI không có chỗ móc vào từng dòng nên chỉ đo theo update. Bộ đo được tạo ở
`ModelCallLoggingChatClient` và đi xuống `AnthropicVertexChatClient` qua `AsyncLocal` như `LlmCacheScope`; client
phải đọc nó **ngay đầu iterator**, vì các lần `MoveNextAsync` sau chạy trong execution context của người tiêu thụ
stream. Số đo hiện ở tooltip ô Duration của popup AI Call Logs và dòng "Stream timing" của bản xuất `.md`.

Bốn lưới đỡ, để một cấu hình sai hay một model lơ là không bao giờ làm chết tính năng:
- **JSON không khớp kiểu mong đợi** ⇒ trả `value = null`, caller fallback về parser tay
  (`RequirementResponseParser`/`BAChatReplyParser`). Reply có JSON hợp lệ nhưng **không trùng field nào** với
  `T` cũng bị coi là không khớp — nếu không, `System.Text.Json` sẽ dựng ra một object toàn giá trị mặc định,
  trông như parse thành công và cướp mất lượt của parser tay.
- **Endpoint từ chối chính `response_format`** bằng 400 nêu tên tham số ⇒ hạ mức và nhớ (xem trên). Endpoint
  **nhận request rồi đóng kết nối giữa chừng** (lỗi tầng truyền tải, không có mã HTTP — thường là decoding bị
  ép theo schema kéo dài quá timeout của gateway) ⇒ gọi lại **một lần** không kèm `response_format`, nhưng
  **không** hạ mức: đứt kết nối có thể chỉ là chuyện của một lượt dài. Không có hai nhánh này thì lỗi bị
  middleware nuốt thành `LlmCallResult` thất bại, và các caller `if (!callResult.IsSuccess) return empty` sẽ tắt
  cổng trong im lặng.
- **Phản hồi thành công mà không có đối tượng JSON nào** (model bỏ qua chỉ dẫn, trả văn xuôi — mọi model, mọi
  mức, kể cả `None`) ⇒ đòi lại **một lần**: nối lượt hỏng (vai assistant) + lời đòi `LlmClient.JsonRetryDemand`
  vào cuối hội thoại, tiền tố giữ nguyên nên đọc được từ cache. Lần đòi lại **không stream** (frame token chỉ cộng
  chữ vào bong bóng, nối vào bản nháp hỏng chỉ ra rác — bản chốt vẫn thay bản xem trước ở cuối lượt). Không đòi
  lại khi phản hồi bị cắt do chạm trần token (lần hai cũng cụt), hay khi đã có JSON mà sai hình dạng (việc của
  parser tay). Lần đòi lại vẫn không có JSON ⇒ trả kết quả lần đầu như trước.
- **Prompt không chứa chữ "json"** khi đang ở mức `JsonObject` ⇒ bỏ `response_format` cho lượt đó (JSON mode bị
  cả DeepSeek lẫn OpenAI từ chối nếu thiếu), khỏi tốn một vòng gọi chắc chắn 400. Không hạ mức đã nhớ — lỗi nằm
  ở prompt, không ở endpoint.

### Giải phẫu `Services/Llm` (một trách nhiệm một file)
Có **ba** đường gọi model — agent (`AgentRunService`), chat/structured của BA (`LlmClient`), eval
(`EvalRunnerService`) — và tất cả chạy qua **cùng một** chồng hạ tầng. Thư mục được cắt theo trách
nhiệm để thêm một thứ mới chỉ phải sửa đúng một file:

| File | Trách nhiệm | Sửa khi… |
|---|---|---|
| `ILlmClient` / `LlmClient` | Điều phối một lượt hỏi–đáp (không có vòng lặp tool): chọn và tự hạ mức structured output (`ResponseFormatLevels`), thử lại khi endpoint từ chối | thêm một mức/chiến lược gọi mới |
| `ModelCallPipeline` | Lắp `IChatClient` theo model + middleware, **giữ lại `LlmCallResult`** middleware dựng ra | (hiếm) |
| `ModelCallLoggingChatClient` | Middleware cắt ngang: budget, deadline, trần token, dựng result, map lỗi, log DB, progress | thêm một mối quan tâm cắt ngang |
| `ModelCallOptions` | Núm vặn của middleware theo từng đường gọi (record) | thêm một núm — **không phải sửa chỗ dựng nào cả** |
| `ModelCallRequestPreview` | Dựng chuỗi JSON "request đã gửi" cho màn Call Log | đổi hiển thị call log |
| `ModelCallLogMarkdown` | Dựng file `.md` "mang lời gọi đi hỏi chỗ khác" từ một/nhiều dòng call log | đổi bố cục bản xuất |
| `OpenAiCompatibility` + `LlmRequestCompatibilityHandler` | Vá **request đi ra** theo từng API (thêm `thinking` cho DeepSeek, thêm hai trường prompt cache cho OpenAI, đổi `max_completion_tokens` → `max_tokens` cho endpoint không phải OpenAI/Azure; gửi lại với `reasoning_effort: "none"` khi request có tool bị từ chối vì nó; còn lại để nguyên) | thêm quirk phía request |
| `LlmCacheScope` | Mang `prompt_cache_key` của lời gọi đang chạy xuống tầng HTTP (`AsyncLocal`) | đổi cách nhóm khóa cache |
| `EndpointQuirks` | Nhận biết endpoint **từ chối** cái gì và sửa hội thoại để thử lại | thêm quirk phía response |
| `LlmJson` | Đọc JSON model trả về: bóc khỏi code-fence, deserialize khoan dung, không ném | (hiếm) |
| `LlmSettings` | Toàn bộ section `"Llm"` của appsettings, đọc **một lần** | thêm một khoá cấu hình |
| `IChatClientFactory` / `OpenAIChatClientFactory` | Dựng client theo `AiModel` (chọn proxy theo endpoint local/remote; endpoint Claude-trên-Vertex ⇒ `AnthropicVertexChatClient`; `claude-code://…` ⇒ `ClaudeCodeChatClient`) | đổi nhà cung cấp/transport |
| `ClaudeCodeChatClient` + `ClaudeCodeCli` | Model Claude qua Claude Code CLI đã đăng nhập (gói Pro/Max): dịch lời gọi M.E.AI ↔ `claude -p` (bản ghi hội thoại, giao thức chữ cho tool, `--json-schema`); tìm và chạy lệnh `claude` | CLI đổi cờ/định dạng stream-json, hoặc đổi giao thức gọi tool |
| `AnthropicVertexChatClient` | `IChatClient` nói Anthropic Messages qua `:rawPredict`/`:streamRawPredict` của Vertex AI — xem [Claude trên Vertex AI](#claude-trên-vertex-ai-bosch-model-farm-endpoint-2) | Anthropic/Vertex đổi giao thức |
| `LlmRetryPolicy` | Chính sách thử lại của SDK, bỏ thử lại khi gateway cắt một lời gọi đã chờ lâu | đổi khi nào được thử lại |
| `LlmProxy` | Dựng `IWebProxy` từ `Llm:Proxy` (địa chỉ, credential Windows, bypass list) | đổi cách app đi qua proxy công ty |
| `IModelCallLogger` / `ModelCallLogger` | Ghi một dòng call log | đổi schema log |
| `IModelConnectionTester` / `ModelConnectionTester` | Nút "Test Connection" — **không** log, **không** tính budget | đổi cách chẩn đoán lỗi cấu hình |
| `LlmCost` + `LlmPrice`, `TokenEstimator` (+ `ImageDimensions`), `MaxOutputTokenResolver`, `PromptBudget` | Bốn phép tính thuần (USD kể cả phần cached input, đếm token — **chữ đếm thật, ảnh ước lượng**, trần output, trần prompt) | đổi công thức |
| `ModelSlotResolver` | Tra model của một [suất model dùng chung](#suất-model-dùng-chung-model-theo-vai-trò); `null` = chưa khai hoặc model đã tắt ⇒ caller chạy model của agent | thêm luật chọn model cho suất |
| `ModelPriceBook` | Nạp bảng đơn giá theo cặp `(ModelId, Endpoint)` — log có endpoint thì lấy giá đúng endpoint đó — và theo `ModelId` cho log cũ/endpoint đã xoá (gộp trùng lấy **bản khai trước** — truy vấn `OrderBy(CreatedAt).ThenBy(Id)`, không phân biệt hoa thường) + `CostFor`/`HasPrice`/`HasAnyPricing` | đổi cách tra đơn giá |

Ba quy ước giữ cho nó không rối lại:
- **`LlmJson` là chỗ ĐỌC JSON model trả về duy nhất.** Trước đây gần chục service tự chép "bóc JSON rồi
  `Deserialize` trong `try/catch`" nên hành vi biên (phản hồi bị cắt, JSON toàn field lạ) mỗi nơi một
  kiểu. Parser dự phòng giờ là một dòng `LlmJson.TryDeserialize<T>(raw)`.
  - **Dãy thoát hỏng được SỬA rồi đọc lại**, thay vì bỏ cả object. Model viết tiếng Việt hay nhả JSON dạng
    ASCII toàn `\uXXXX`, và chỉ cần MỘT dãy rụng một chữ số hex là cả phản hồi mất trắng: ca thật (dự án
    JD Libary, lượt 6) là `\u1E1y` giữa chữ *"vậy"* — `BAChatReplyParser` rơi về nhánh text thuần và
    **nguyên khối JSON** lên khung chat như một lượt trả lời của BA. Cách sửa cố ý **mất ký tự chứ không
    đoán ký tự**: dãy `\u` hỏng bị bỏ hẳn, dấu `\` đứng trước một escape lạ thì bỏ dấu `\`. Đoán chữ mà
    model định viết là bịa nội dung nghiệp vụ; rụng một chữ trong một câu thì vẫn còn đọc được và còn
    thấy được. Chỉ chạy khi lần đọc đầu đã ném, và **không** chữa hỏng cấu trúc — `{"a": }` vẫn trả `null`
    để caller dùng parser dự phòng.
  - **Thẻ tham số tool lọt vào JSON được dựng lại thành object.** Qua tool `structured_response`,
    `claude-sonnet-5-5` thỉnh thoảng viết một object lồng bằng cú pháp thẻ của lời gọi tool:
    `"aiDesignSpec": "\n<parameter name=\"content\"># AI Design Spec…"`. JSON vẫn hợp lệ, chỉ sai kiểu, nên
    trước đây caller rơi vào khung dự phòng trong khi toàn bộ nội dung nằm ngay trong phản hồi (4 ca từ
    2026-11-15: Product Brief ×2, AI Design Spec, vòng sửa spec). Chỉ sửa đúng hình dạng **thẻ ở ĐẦU chuỗi**
    (`<parameter name="X">…[</parameter>]` ⇒ `{"X": "…"}`), chỉ khi lần đọc đầu đã ném.
  - **Object đầu không dùng được thì lấy object đọc được CUỐI CÙNG đứng đầu dòng phía sau.** Ca thật (JD
    Library, AI Design Spec V3): ~35k ký tự spec đổ thô sau thẻ làm hỏng object đầu, rồi model viết lại trọn
    câu trả lời thành một object hợp lệ ở dòng mới. Chỉ xét `{` đầu dòng để không bóc nhầm object con giữa
    nội dung; object đầu đọc được thì vẫn dùng object đầu như trước.
- **`LlmSettings` là chỗ ĐỌC config `Llm:*` duy nhất.** Trước đây ba service tự đọc
  `Llm:RequestTimeoutSeconds` kèm ba hằng mặc định riêng — sửa một chỗ là lệch ngay với hai chỗ kia.
- **`ModelPriceBook` là chỗ TRA đơn giá model duy nhất.** `LlmCost` chỉ là công thức; bước "ModelId nào
  giá bao nhiêu" trước đây được chép thành ba bản — trang Usage, bảng chất lượng, `BudgetGuard` — mỗi bản
  một hàm `CostFor` riêng. Đó là cách con số trên màn hình Usage và trần `BudgetGuard` trôi lệch nhau mà
  không ai thấy: admin đặt trần theo số họ đọc được, guard lại tính bằng bản sao khác. Cùng lý do đó,
  truy vấn nạp bảng **phải có `ORDER BY`**: cùng một `ModelId` khai ở hai endpoint khác giá mà thứ tự
  dòng do DB quyết định thì đơn giá đổi theo từng lần nạp, và ba nơi đọc lại lệch nhau ngay trong cùng
  một khoảnh khắc — lấy bản khai trước (`CreatedAt`, phá hòa bằng `Id`).

---

## Hệ thống Prompt

### Nguồn prompt & độ phân giải

Prompt gốc là file `.md` dưới `/Prompts` (copy ra output khi build). `PromptTemplateService.Get(key)` giải theo thứ tự:

1. Hỏi `IPromptOverrideProvider` (`DbPromptOverrideProvider`) — bản **active** trong bảng `PromptTemplateVersions` (sửa runtime qua **Prompt Studio**, cache IMemoryCache 30s, ghi là invalidate ngay). **Fail-open**: DB lỗi ⇒ rơi về file.
2. Không có override ⇒ nội dung file.

Nghĩa là: sửa prompt qua Prompt Studio **có hiệu lực ngay không cần deploy**, và app không bao giờ hỏng vì bảng version.

### Quy ước hình thức (chốt bằng `PromptConventionTests`)

Prompt là file `.md` không được compiler soi, nên mỗi lần thêm một bước pipeline lại có thêm một file
được chép từ file gần giống nhất rồi sửa — sau vài vòng thì mỗi file một kiểu. Bốn quy ước dưới đây được
**test chốt lại**, sai là fail build chứ không âm thầm trôi:

| Quy ước | Vì sao |
|---|---|
| Dòng đầu là `# Vai trò: <vai> — <việc>` | mở file ra biết ngay ai làm gì; 9 ngoại lệ khai báo trong `RoleHeadingExempt` kèm lý do (năm khối ngữ cảnh `organization-*`, `ai-design-spec-patterns`, `Shared/revision`, `Developer/poc-uat-fix`, `Shared/tool-agent-native` — đều là khối ghép vào prompt khác chứ không phải prompt của một vai) |
| Mục đầu ra tên **duy nhất** `## ĐỊNH DẠNG TRẢ LỜI (BẮT BUỘC)` | trước đây cùng một việc mang 4 tên khác nhau (`## ĐỊNH DẠNG ĐẦU RA`, `## Yêu cầu đầu ra`, `## Đầu ra`, `## Định dạng`), so hai prompt cạnh nhau phải dịch tên mục |
| `{{input}}`/`{{persona}}` nằm dưới heading `# ĐẦU VÀO: <tên khối>` | đánh dấu rõ ranh giới CHỈ DẪN ↔ DỮ LIỆU |
| Placeholder phải có trong bản đăng ký `KnownPlaceholders` | thêm `{{x}}` mà quên `.Replace(...)` thì chuỗi `{{x}}` đi thẳng tới model: không có exception, chỉ có câu trả lời tệ hơn |

Hai điều **KHÔNG** làm khi dọn prompt:

- **Đừng đổi tên file** (kể cả bump `.vN`). `PromptKey` là khoá của `PromptTemplateVersions` và của
  `EvalScenario.PromptKey` — đổi tên là mồ côi toàn bộ lịch sử Prompt Studio và điểm eval của template đó.
  Phiên bản nội dung đã có Prompt Studio lo.
- **Đừng gộp phần trùng lặp mà chưa đọc test đi kèm.** Một số chỗ trùng là **cố ý**: luật "hằng số của
  khối ngữ cảnh không phải lời người dùng" sống ở cả `organization-scope.v1.md` lẫn `requirement-chat.v4.md`
  vì Prompt Studio có thể override khối ngữ cảnh, và vì eval chạy prompt chat một mình —
  `BAChatScopeConflictRuleTests` chốt cả hai bản. Thứ trùng là **luật**; tên riêng của tổ chức thì chỉ nằm
  ở khối `organization-*` (xem mục ngay dưới).

### Quy ước nội dung của prompt nền BA chat (chốt bằng `BAChatPromptHygieneTests`)

`requirement-chat.v4.md` đi kèm **mọi lượt của mọi dự án** và được gửi nguyên văn cho nhà cung cấp LLM, nên
nó chỉ chứa **luật, lý do của luật và ví dụ minh hoạ**:

| Quy ước | Vì sao |
|---|---|
| **Không chép biên bản sự cố vào prompt** — không tên dự án, số lượt, thời lượng, số liệu file thật, không chữ "Ca thật" | model không dùng được các chi tiết đó; chúng rò chéo sang dự án khác (người dùng nào cũng moi được prompt) và ví dụ ✅ chép thiết kế của dự án cũ là mớm sẵn đáp án cho dự án mới cùng nghiệp vụ. Lịch sử của một luật nằm ở **comment của test chốt luật đó** và ở git |
| **Cặp ❌/✅ nằm trong khối `<example>`**, lấy từ **nhiều nghiệp vụ khác nhau** (bảo trì, mua hàng, mượn dụng cụ, đào tạo, nghỉ phép, đặt xe…) | model bám ví dụ rất sát: ví dụ dồn vào một nghiệp vụ thì chip và tên trạng thái của nghiệp vụ đó rò sang dự án không liên quan. Mục *"Cách đọc các ví dụ"* ở đầu prompt nói rõ ví dụ không phải dữ kiện của dự án đang chat |
| **Không từ vựng riêng của tổ chức** (tên công ty, tên nhà máy, mã orgUnit, tên hệ thống nội bộ) | chúng thuộc ba khối `organization-*.md`; prompt chat chỉ **trỏ tới khối theo tên** (*"Nền tảng đã chốt của nhà máy"*, *"Ranh giới phạm vi"*, *"Bối cảnh tổ chức"*) |
| **Mỗi luật nói một lần, ở mục của nó**; mục *"Soát lần cuối trước khi gửi"* chỉ là sáu dòng trỏ lại | danh sách cấm lặp ở cuối prompt trôi lệch với bản gốc sau vài lần sửa, và chữ in hoa/"TUYỆT ĐỐI" dày đặc làm model đời mới áp luật quá tay |

Thêm một luật mới sau một sự cố: viết **luật + lý do + một cặp ❌/✅ đã khái quát hoá** vào prompt, còn
chi tiết sự cố (dự án nào, lượt nào) ghi vào comment của test.

Ngược lại, **hành vi sâu theo vai thuộc `instruction.md`, việc của từng bước thuộc template bước**. Trước
đây `Developer/instruction.md` chép lại nguyên giao thức dựng POC của `poc-preview.v1.md` rồi hai bản
trôi lệch nhau (bản trong instruction thiếu hẳn tầng tự kiểm runtime, `pocSelfTest`/`pocScenarios`,
và mục REGRESSIONS) — agent đọc được hai đặc tả khác nhau cho cùng một việc.

### Danh mục prompt

| File | Dùng cho |
|---|---|
| `BusinessAnalyst/requirement-chat.v4.md` | Lượt chat BA. Mỗi lượt chỉ chở câu hỏi MỚI: cấm kể lại điều người dùng vừa trả lời/vừa bấm xác nhận (*"Mình ghi nhận: …"*) — chỉ nhắc lại khi gỡ mâu thuẫn, khi chốt phần BA tự diễn dịch thêm (tên trạng thái, kịch bản, ví dụ số), khi hỏi bổ sung về điều nói từ lượt cũ (*QUY TẮC PHÁT LẠI*), và ở nhịp tóm tắt kiểm chứng (`BAChatPlaybackRuleTests`). Ma trận phân quyền bị CẤM hỏi bằng câu hỏi và KHÔNG là một nhóm của checklist (BA soạn ngầm bằng lượt riêng `permission-matrix-draft.v1.md` ở bước "Write Requirement"; người dùng xem/sửa ở popup — xem [requirement-flow.md](requirement-flow.md#bảng-phân-quyền-ba-tự-soạn-người-dùng-sửa-ở-popup)); nhóm «Thông báo / nhắc nhở» cũng bị cấm hỏi (không chốt ở buổi phỏng vấn — khối `NotificationDeferred` "KHÔNG hỏi, chỉ ghi nhận"; xem [requirement-flow.md](requirement-flow.md#nhóm-thông-báo-không-chốt-ở-buổi-phỏng-vấn)). File này cũng giữ luật **không hỏi người dùng về THIẾT KẾ GIAO DIỆN** — cần màn hình nào, nút/chức năng nào đặt ở màn nào, gom ra sao: đó là việc của BA, bản thiết kế UX do lượt thiết kế ngầm quyết, và người dùng góp ý giao diện ở POC Review (`InterviewTablePromptTests.ChatPrompt_ForbidsAskingTheUserForScreenDesign`). Nhóm «Báo cáo / thống kê» thì NGƯỢC LẠI: chỉ hỏi bằng câu hỏi (BA đề xuất chip, người dùng tích), và bảng của nó không bao giờ được bày ra — hệ thống ráp ngầm SAU khi nhóm đã `[RÕ]` (`ReportMapGate`, prompt `report-map-draft.v1.md`) — xem [requirement-flow.md](requirement-flow.md#bảng-báo-cáo-gom-về-một-màn-hình-tổng-quan). Prompt còn phải NÓI ra ba chốt chặn tất định mà code áp lên chính lượt của nó, nếu không model viết lại đúng hình dạng bị chặn ở mọi lượt (`InterviewGuardPromptRuleTests`): câu **mở** của nhóm «Luồng ngoại lệ» phải đứng một mình (câu đóng có chip cụ thể thì được gộp) và cả nó lẫn nhóm «Báo cáo» đều bị **xóa bộ chip có/không** (`InterviewQuestionRules`); lượt user nhắc tới một file mà dự án chưa có tài liệu nguồn nào thì lượt trả lời **bị thay bằng lời xin file** (`SourceRequestTurn`); và `openEnded: true` KHÔNG cứu được một lượt không hỏi gì khỏi chốt chặn lượt câm. Prompt còn phải dạy cờ `summaryCheck` — cờ model tự khai cho nhịp tóm tắt kiểm chứng, thứ DUY NHẤT cho code biết lượt nào được bù bộ hai chip xác nhận (`SummaryCheckFlagRuleTests`); code không đoán theo chữ nữa. **Lượt chat không có trường bảng nào** — mọi bảng do lượt soạn riêng dựng (`flow-map-draft`, `report-map-draft`, `ux-inventory`, `permission-matrix-draft`). Mục *"LUỒNG CHÍNH VÀ LUỒNG NGOẠI LỆ LÀ VIỆC CỦA BẠN"* dạy BA tự định nghĩa luồng: không bắt người dùng liệt kê luồng/bước, đào ngoại lệ bằng tình huống cụ thể kèm cách xử lý đề xuất thành chip, đề xuất luồng gọn hơn, và đọc lại trình tự bước ở nhịp tóm tắt kiểm chứng (`InterviewTablePromptTests.ChatPrompt_HasNoTableField_AndOwnsTheFlowsAsTheBAsJob`). **Lệnh cấm hỏi lẻ phân quyền và thông báo cũng không còn ở đây**: chúng sống ở `BAChatPromptBlocks.PermissionMatrixDeferred` (một nhánh trạng thái của cổng, chỉ vào ngữ cảnh ở đúng lượt còn hiệu lực) / `NotificationDeferred` (vô điều kiện, đi cùng chốt chặn `CoverageUnaskedGroupGuard`); file này giữ con trỏ tới khối đó cùng bất biến thứ hai — *không có khối cấm ⇒ hỏi nhóm ấy như mọi nhóm khác*, đường thoát của dự án không có vòng đời trạng thái nào (`InterviewTablePromptTests`, [requirement-flow.md](requirement-flow.md#lệnh-cấm-hỏi-lẻ-ở-lại-code-và-vì-sao-nó-không-đi-cùng-đường)). Ba luật giữ NHỊP của buổi phỏng vấn cũng ở file này — *đi hết một chủ đề rồi mới sang chủ đề khác* (bản đồ bao phủ là danh sách kiểm, không phải thứ tự hỏi), *cầm từ 2 câu đóng độc lập thì gộp*, và *BA chủ động đề xuất ý tưởng* qua một lượt đứng riêng mà người dùng tích mới vào phạm vi — cùng con trỏ tới khối `## CHẶNG VỀ ĐÍCH` mà code đính khi quá ngân sách lượt (`InterviewPaceRuleTests`, [requirement-flow.md](requirement-flow.md#nhịp-của-buổi-phỏng-vấn-một-giờ-đi-hết-từng-chủ-đề-ba-đề-xuất-ý-tưởng)). Mọi câu hỏi về quy trình, vai trò, trạng thái phải **mở bằng mốc thời gian** *"Hiện nay, …"* hoặc *"Ở ứng dụng mới, …"*, một câu một mốc (`BAChatTimeFrameRuleTests`, [requirement-flow.md](requirement-flow.md#mốc-thời-gian-câu-hỏi-nói-rõ-hiện-nay-hay-ở-ứng-dụng-mới)). Câu **ngoài phạm vi** (giá vàng, thời tiết, nhờ viết code…) thì không trả lời: model chỉ khai `offTopic: true` với `message` rỗng, hệ thống dựng trọn lượt — mục *CÂU NGOÀI PHẠM VI*, cùng luật ở `requirement-change.v1.md` ([requirement-flow.md](requirement-flow.md#câu-ngoài-phạm-vi-cặp-hỏiđáp-trong-suốt)) |
| `BusinessAnalyst/requirement-change.v1.md` | Lượt chat BA ở **chế độ yêu cầu thay đổi** — sau khi Product Brief đã duyệt (`RequirementChangeMode`). Prompt gọn (~11.000 ký tự so với ~100.000 của `requirement-chat.v4.md`): hiểu thay đổi → đối chiếu Brief đã duyệt (đã có / ngược với Brief / mới) → chỉ hỏi phần nghiệp vụ còn thiếu của riêng thay đổi đó → mời bấm "Write Requirement". Tự chở các luật cấm hỏi mà ở chế độ phỏng vấn do khối bảng chở (giao diện, phân quyền, thông báo) và danh sách 12 nhãn nhóm cho trường `group` (`RequirementChangePromptTests`). Ngữ cảnh đi kèm: xem [requirement-flow.md](requirement-flow.md#sau-approve-khung-chat-chuyển-sang-chế-độ-yêu-cầu-thay-đổi) |
| `BusinessAnalyst/source-ack.v3.md` | Lượt ĐỌC tài liệu nguồn (docx/xlsx/PDF/HTML/ảnh) ngay sau upload — MỘT lượt cho mọi loại nguồn: nói ngay cách hiểu tài liệu, nêu các **phát hiện** nối tài liệu với điều người dùng đã kể (nhận khối `## BỐI CẢNH HỘI THOẠI` do `BASourceAckPrompt.ConversationContext` dựng), rồi kết bằng **đúng một câu hỏi khai thác**. CẤM cụm "Chỗ chưa chắc" (điều chưa chắc viết thành giả định *"mình hiểu là…"*), CẤM câu xin xác nhận bản đọc, CẤM bắt người dùng rà/gửi bảng cột. Với bảng tính, BA trả `columns` (**bảng cột**: mỗi cột một dòng, ý nghĩa ĐIỀN SẴN, `used` theo nghiệp vụ) và hệ thống LƯU LUÔN; file nào cần bảng do khối `## BẢNG CỘT CỦA LƯỢT NÀY` (`BASourceAckPrompt.ColumnScope`) nói ra. Kiêm ghi `sourceNotes` cho các hình — lượt DUY NHẤT model nhìn thấy ảnh. Luật chốt bằng `SourceAckRuleTests`: nghĩa của cột lấy từ khối `#### Thống kê cột`, quy mô từ `#### Tổng quan file`, đọc các cột cạnh nhau, và **hai loại cột của hệ cũ** (hạ tầng + dẫn xuất như `Days Rem`) không được dùng — xem [requirement-flow.md](requirement-flow.md#lượt-đọc-file-hiểu-luôn-rồi-hỏi-tiếp) |
| `BusinessAnalyst/flow-map-draft.v1.md` | `flows` — RÁP bảng luồng nghiệp vụ (`FlowMapDraftService`, purpose `BAFlowMapDraft`). Bước ĐẦU của phần thiết kế ở "Write Requirement" (`DesignPreparationService`, cổng `FlowMapGate.ShouldDraft`): đọc điều đã ghi nhận của năm nhóm bản đồ (vai trò, luồng chính, ngoại lệ, vòng đời, quy tắc), bảng đang có và hội thoại; trả luồng chính + ngoại lệ, mỗi luồng một chuỗi bước `{actor, action, outcome}`. Người dùng không rà bảng này — họ đọc nó qua mục «Luồng sử dụng điển hình» của Product Brief. Ráp lại thì giữ NGUYÊN VĂN bước không đổi (bản thiết kế UX nối tác vụ với bước bằng chữ). Không có trường `evidence`, không có cờ giữ/bỏ (`InterviewTablePromptTests.TablesWithoutEvidence` so prompt với contract). Lỗi ⇒ vòng soạn dừng — xem [requirement-flow.md](requirement-flow.md#bảng-luồng-ba-ráp-ở-write-requirement-người-dùng-đọc-nó-trong-product-brief) |
| `BusinessAnalyst/ux-inventory.v1.md` | `objects` + `tasks` + `outsideSoftware` — tầng 1–2 của [bản thiết kế UX](requirement-flow.md#bản-thiết-kế-ux-ba-dựng-danh-mục-tác-vụ-uiux-tổ-chức-màn-hình): BA kê ĐỐI TƯỢNG (vòng đời, danh mục hay nghiệp vụ, có dòng chi tiết hay không, [hình dạng dữ liệu](requirement-flow.md#hình-dạng-dữ-liệu-cây-dòng-thời-gian-mạng-quan-hệ) `shape` cây / dòng thời gian / mạng quan hệ — KHÔNG ước lượng số trường, việc đó của `ux-data-model.v1.md`, lượt đó đặt trường cha / hai trường ngày / trường nối mà hình dạng cần) và TÁC VỤ (ai làm việc gì trên bản ghi nào, phục vụ bước luồng nào — chép đúng chữ bảng luồng). Chạy trong lượt thiết kế (`UxDesignService`, purpose `BAUxInventory`); bước còn mồ côi được hỏi lại đúng một lần (purpose `BAUxInventoryOrphans`, nối vào cùng hội thoại). Không kể tác vụ báo cáo — code gieo tất định từ bảng báo cáo. Code giữ ID cũ, kéo bước về chữ bảng luồng và chỉ nhận bước ngoài phần mềm đang mồ côi (`UxInventoryBuilder`) |
| `BusinessAnalyst/ux-data-model.v1.md` | `objects[]` → `{object, fields[], removed[]}` — [trường dữ liệu](requirement-flow.md#trường-dữ-liệu-lượt-mô-hình-dữ-liệu-6e-và-popup-xem-bảng-dữ-liệu) của từng đối tượng: tên tiếng Anh Title Case, `type` (một giá trị của `UxFieldType`), bắt buộc, duy nhất, độ dài, min/max, mẫu nhập, lựa chọn của `enum`, đối tượng trỏ tới của `reference`, công thức của trường tính ra, câu báo lỗi, cờ `system`. Chạy ở lượt thiết kế UX ngay sau danh mục, TRƯỚC lượt UiUx (`UxDataModelService`, purpose `BAUxDataModel`; một vòng sửa theo `UxDataModelLint`: `BAUxDataModelRevision`). Lần soạn lại chỉ bổ sung: trường người dùng đã sửa không bị viết đè, trường họ đã xoá không được đề xuất lại (`UxDataModelBuilder.Merge`). Fail-open. Kết quả thành `## 6e. Field Catalog` của spec |
| `UiUx/ux-blueprint.v1.md` | `screens` + `navigation` — tầng 3 của bản thiết kế UX, model của agent UiUx (không cấu hình thì dùng model BA; purpose `UiUxBlueprint`, vòng phản biện `UiUxBlueprintRevision`). Đầu vào là một khối JSON (`UxDesignInput`: vai, đối tượng, tác vụ có ID, luồng gắn ID tác vụ, báo cáo kèm chỗ đứng, phạm vi dữ liệu, bản đang có, góp ý thiết kế) và chế độ `design`/`patch`/`feedback`. Dạy **pattern library** dưới dạng bảng "Khi … thì …", luật đặt hành động (vị trí, độ nổi, hiện theo trạng thái, modal hay trang) và luật đặt tên màn; kể đủ mọi mã lỗi của `UxBlueprintLint` vì vòng phản biện gửi lại đúng mã đó (`UxBlueprintPipelineTests`). Trường `purpose` nói màn hình LÀ GÌ, không kể AI LÀM GÌ |
| `BusinessAnalyst/permission-matrix-draft.v1.md` | `rows` — SOẠN bảng phân quyền (`PermissionMatrixDraftService`, purpose `BAPermissionMatrixDraft`; chế độ bổ sung dòng cho tác vụ mới và cột cho vai mới: `BAPermissionMatrixPatch`). Chạy ở bước "Write Requirement" ngay sau lượt thiết kế UX (`DesignPreparationService`, cổng `PermissionMatrixGate.ShouldDraft` / `MissingTasks` / `MissingRoles`): mỗi **tác vụ** một dòng, khóa bằng `taskId` chép đúng ID, mỗi ô vai trò một mã phạm vi `own`/`unit`/`all` hoặc trống, kèm `evidence` khi người dùng đã nói thẳng quyền đó. Kết quả lưu thẳng vào `Project.PermissionMatrix` và người dùng xem/sửa ở popup; lỗi thì vòng soạn Brief vẫn đi tiếp (Brief không đọc bảng này) — xem [requirement-flow.md](requirement-flow.md#bảng-phân-quyền-ba-tự-soạn-người-dùng-sửa-ở-popup) |
| `BusinessAnalyst/report-map-draft.v1.md` | `dashboard` + `reports` — RÁP bảng báo cáo từ các báo cáo người dùng đã chọn/đã kể (`ReportMapDraftService`, purpose `BAReportMapDraft`). Chạy **một lần**, ở đầu lượt chat mà nhóm «Báo cáo / thống kê» vừa `[RÕ]` (bước "Write Requirement" ráp bù nếu lần đó lỗi); kết quả lưu thẳng vào `Project.ReportMap` và mỗi báo cáo thành một tác vụ báo cáo của bản thiết kế UX — người dùng không rà bảng này, nên prompt cấm báo cáo không được chọn và báo cáo rải thêm. Prompt còn XẾP CHỖ từng báo cáo: mặc định gom trên màn tổng quan `dashboard`, `filteredList` cho báo cáo chỉ là danh sách lọc của một màn làm việc, `ownScreen` chỉ khi người xem/phạm vi dữ liệu khác hoặc là bảng chi tiết theo kỳ để xuất file. Xem [requirement-flow.md](requirement-flow.md#bảng-báo-cáo-gom-về-một-màn-hình-tổng-quan) |
| `BusinessAnalyst/turn-judge.v1.md` | **Lượt trọng tài của lượt chat — nửa khó** (`InterviewJudge.JudgeTurnAsync`, mục đích `BATurnJudge`, luôn chạy model BA): đọc sổ "đã hỏi" THEO LƯỢT kèm câu người dùng đáp sau mỗi lượt, cùng lượt BA vừa soạn, trả `repeats` — câu xin lại thông tin người dùng **đã** đưa (đã trả lời, hoặc đã nói không biết / không có); câu người dùng bỏ qua được hỏi lại một lần, lần thứ ba mới là hỏi lại; xin gửi chính file người dùng vừa nhắc không phải hỏi lại câu về công cụ đang dùng; cùng chủ đề nhưng khác mốc *hiện nay* / *ứng dụng mới* không phải hỏi lại. Chỉ phán, không viết lại; phán theo NGHĨA ở mọi ngôn ngữ — thay cho các bảng cụm từ tiếng Việt từng nằm trong code. Fail-open — xem [requirement-flow.md](requirement-flow.md#lượt-trọng-tài-interviewjudge) |
| `BusinessAnalyst/turn-signal-judge.v1.md` | **Lượt trọng tài của lượt chat — nửa dễ** (cùng điểm gọi, song song; mục đích `BATurnSignalJudge`, chạy model của [suất `Judge`](#suất-model-dùng-chung-model-theo-vai-trò) nếu đã khai): đọc lượt BA và lượt người dùng hiện tại — KHÔNG có sổ "đã hỏi" — trả `emptyChips` (chip không chở câu trả lời), `dissentChips` (chip bác lại mà chưa nói cái đúng — chỉ gắn nhãn cho UI), `yesNoChips` (bộ chip chỉ là một cặp có/không), `userMentionsExistingSource`, `asksForFile` |
| `BusinessAnalyst/coverage-question-judge.v1.md` | **Lượt trọng tài của danh sách câu hỏi tồn đọng** (`InterviewJudge.JudgeOpenQuestionsAsync`, mục đích `BACoverageQuestionJudge`), chạy ngay sau lượt distill bản đồ: trả `drop[]` — câu hỏi phải bỏ vì bản đồ đã trả lời (`answered`, kèm `evidence` trích nguyên văn mẩu đã ghi nhận; mẩu `Hiện nay:` không trả lời được câu hỏi về ứng dụng mới), rỗng nghĩa (`hollow`) hoặc chỉ tường thuật trạng thái (`not-a-question`). `CoverageQuestionGuard` thi hành. Luôn chạy trên model BA — xem [requirement-flow.md](requirement-flow.md#lượt-trọng-tài-interviewjudge) |
| `BusinessAnalyst/product-brief.v3.md` | Sinh Product Brief (Write Requirement). Cách làm cũ (mẩu `Hiện nay:` của bản đồ) không được viết thành chức năng: giữ nội dung nghiệp vụ, bỏ cơ chế của công cụ cũ. Nhận thêm khối **"Trạng thái đã chắt từ hội thoại"** (bản đồ bao phủ / `OpenQuestions`) làm danh sách kiểm — xem [requirement-flow.md](requirement-flow.md#chỉ-mục-của-chính-hội-thoại-đi-kèm-lượt-soạnsoátsửa-brief) — cùng **bản Brief đã duyệt gần nhất** và **tóm tắt hội thoại cũ** khi transcript đã bị cắt bớt: [Ngữ cảnh gửi lên model ở vòng soạn Brief](requirement-flow.md#ngữ-cảnh-gửi-lên-model-ở-vòng-soạn-brief) |
| `BusinessAnalyst/product-brief-review.v2.md` | Vòng tự soát Product Brief. Mở đầu bằng phép **đối chiếu máy móc** khối "Trạng thái đã chắt từ hội thoại" với bản nháp, rồi mới soi bằng mắt; ngoài các lỗi so với hội thoại còn bắt ba lỗi nhìn thấy được ngay trong chính bản nháp: tài liệu tự mâu thuẫn, tính năng không có màn hình/vai trò để thực hiện, và dữ liệu mồ côi (`BriefTraceabilityRuleTests`); cộng loại thứ mười: cách làm cũ viết thành chức năng của ứng dụng (`BAChatTimeFrameRuleTests`). Nội dung truy được về bản đã duyệt/tóm tắt là **hợp lệ**, không tính là "tự thêm ngoài hội thoại" |
| `BusinessAnalyst/ai-design-spec.v1.md` | Sinh AI Design Spec sau Approve. Có bản thiết kế UX thì cùng system prompt này phục vụ **nhiều lượt**: một lượt khung (`BAAiDesignSpec`, mọi mục trừ thân từng màn của `## 6`, nối `RequirementDocsService.SpecSkeletonInstruction`) rồi các lượt nhóm ≤ 3 màn chạy song song (`BAAiDesignSpecScreens`, thử lại riêng một lần `BAAiDesignSpecScreensRetry`; màn bị bỏ sót viết bù bằng `BAAiDesignSpecScreensRefill`; lời dặn `ScreensInstruction`, trả `{assistantMessage, screensMarkdown, assumptions}` — `assumptions` là giả định cấp field, code nối vào `## 10`) — mọi lượt chung tiền tố system + prompt dữ liệu, lời dặn riêng nằm ở cuối; lý do và luồng ở [requirement-flow.md](requirement-flow.md#approve-requirement-và-sinh-ai-design-spec). Không có bản thiết kế ⇒ một lượt như mọi khi. Mục `## 6b. Permission Matrix` chỉ là dòng giữ chỗ: `PermissionSpecSection` dựng nó từ bảng phân quyền đã chốt (mỗi tác vụ một dòng `PM-n`, phạm vi thành điều kiện lọc; chưa chốt ⇒ `- Không có`); `SpecBriefParityChecker` soát quy tắc (có bản thiết kế thì ngay trên bản khung, trước các lượt nhóm màn; không có thì cả màn hình lẫn quy tắc trên spec một lượt) và cho BA sửa một vòng nếu lệch. Có bản thiết kế thì `## 6` **không kể lại** vị trí/độ nổi/điều kiện/form của hành động hay vai nào thấy nút — §6c/§6b do code chèn nguyên văn; §6 gọi hành động bằng nhãn và chỉ viết field, validation, điều xảy ra sau khi bấm, phạm vi dữ liệu thành hành vi lọc. Câu trả lời là JSON **phẳng** `{assistantMessage, aiDesignSpecContent}` — không lồng object, vì object lồng chính là chỗ model viết nhầm bằng thẻ tham số tool. Đường này **không có khung dự phòng**: không đọc được nội dung spec thì hỏi lại đúng một lần (`BAAiDesignSpecRetry`, nối `RequirementDocsService.SpecFormatReminder`), vẫn không được thì task lỗi, không lưu spec nào; một nhóm màn hỏng sau lần thử lại cũng làm task lỗi như vậy. Mục `## 9. Developer Instructions` mô tả mô phỏng đăng nhập bằng bộ chọn VAI, cấm liệt kê "persona demo" gắn tên người (xem [workspace-and-poc.md](workspace-and-poc.md)). Mục `## 10. Assumptions` liệt kê bằng ngôn ngữ nghiệp vụ những điều spec tự quyết vì Product Brief không nói. Khung 10 mục (1–7, 6b, `## 8. Business Rules`, `## 9. Developer Instructions`, 10) **cố ý không có** mục mô hình dữ liệu, danh sách API, ví dụ tính thử hay Acceptance Criteria: spec chỉ phục vụ dựng POC (POC là một file HTML, không backend), thiết kế dữ liệu/API thuộc bước "Đề xuất kiến trúc", còn tiêu chí nghiệm thu thuộc tài liệu kỹ thuật, (`TechLead/architecture-design[-bosch].v1.md`) sau khi POC được duyệt; tên trường/trạng thái nằm ở cột bảng/field của `## 6` và chuyển trạng thái của `## 8` — **Luật sống một chỗ ở system prompt**: mục "Đầu vào" kể các khối dữ liệu có thể có và mỗi khối đổ vào mục nào của spec; prompt người dùng (`RequirementPromptBuilder.BuildAiDesignSpec`) chỉ chở dữ liệu, mỗi khối một dòng tiêu đề — không còn đoạn "Bắt buộc với bảng này…" sau mỗi khối, khối thông báo hay đoạn "Your task" nhắc lại system prompt (log PTW 2026-12-06: cùng luật "không thêm màn/bước/vai" có mặt năm lần). `## 5. Navigation Structure` chỉ ghi một dòng giữ chỗ khi có bản thiết kế UX — `UxSpecSections` thay trọn thân mục. **Mỗi điều một chỗ nói**: luật nghiệp vụ sống ở §8, §6 chỉ nêu hành vi giao diện rồi dẫn chiếu `(BR-n)`; một luật một BR (không BR "tóm tắt"); điểm cần người dùng xác nhận nói đầy đủ một lần ở §10, chỗ khác ghi `(mục 10)`; một khái niệm một tên (luật theo nhóm của danh mục gọi đúng giá trị nhóm); spec không nhắc chuyện được viết nhiều lượt — ca PTW 2026-12-07: «Approve as Delegate»/«Confirm LOTO» bị kể ở 11 chỗ, `Electrical Panel Connection` sống cạnh nhóm `Electrical`, và §9 lộ câu "Mục 6 sẽ được ghép đặc tả từng màn sau". Prompt Studio đang ghi đè file này bằng bản cũ thì thiếu các luật đã dời vào (thông báo, Ô ĐẾM của báo cáo, điểm lệch phân quyền) — nạp lại bản file; bản cũ vẫn chạy được (lời dặn của từng lượt nằm ở prompt người dùng, §6b nó bảo chép thì code thay) |
| `BusinessAnalyst/ai-design-spec-patterns.v1.md` | Cách đặc tả RIÊNG của từng dạng màn (`master-data`, `queue`, `list-detail`, `wizard`, `calendar`, `library`, `tree`, `timeline`, `graph`), mỗi dạng một mục `## <giá trị UxPattern>`. `SpecPatternGuide` chỉ đính vào prompt spec các mục mà bản thiết kế của dự án thật sự có (trước đây cả sáu đoạn nằm cố định trong `ai-design-spec.v1.md`). Tên mục sai là mục không bao giờ được chọn — `SpecPatternGuideTests` chặn |
| `BusinessAnalyst/uat-scenarios.v1.md` | Sinh bộ kịch bản đi-từng-bước từ spec TRƯỚC khi dựng POC — viết như buổi BA demo (mỗi kịch bản một việc, phủ các màn hình chính, xếp theo trình tự dùng thật); vừa là hướng dẫn sử dụng ở trang POC Review, vừa là đích của cổng `PocUatCoverage`. Mỗi bước trả `{ text, actions }`: câu cho người + kế hoạch thao tác cho máy lái thử (6 loại `role`/`open`/`click`/`fill`/`select`/`check`, mỗi việc trong câu một thao tác) — xem [delivery-pipeline.md](delivery-pipeline.md#kịch-bản-nghiệm-thu-uat-là-đích-của-bước-poc-không-phải-phụ-lục). Bản ghi đè cũ ở Prompt Studio (bước là chuỗi) vẫn chạy: bộ kịch bản chỉ thiếu kế hoạch |
| `BusinessAnalyst/technical-docs.v1.md` | Sinh BRD/SRS/FSD/UserStories (bước `TechnicalDocs`, đang tạm tắt) |
| `BusinessAnalyst/conversation-summary.v1.md` | Gộp tóm tắt hội thoại (bộ nhớ dài hạn) |
| `BusinessAnalyst/user-memory.v1.md` | Chắt lọc hồ sơ user. Lượt người dùng mang nhãn nguồn gốc (`UserTurnOrigin`); cấm suy đặc điểm từ hành vi do giao diện quy định (bấm chip, thẻ hỏi gộp, bảng) — xem [requirement-flow.md](requirement-flow.md#bộ-nhớ-cấp-người-dùng-personalization--càng-nói-càng-hiểu-user) |
| `BusinessAnalyst/checklist-gap.v3.md` | Rút "khoảng trống checklist" ở mốc **duyệt Product Brief** — ưu tiên ghi chú người dùng ghim lên bản đó, không có ghi chú thì rà hội thoại; trả JSON `{items:[{text,rationale,evidence,reinforces}]}`: khoảng trống đã có trong checklist thì trỏ mã `[Cn]` của mục đó ở `reinforces` thay vì viết câu mới ([vì sao](requirement-flow.md#chống-trùng-và-nhiễu-khi-checklist-lớn-dần)) |
| `BusinessAnalyst/poc-feedback-gap.v2.md` | Rút bài học từ ghi chú POC đã gửi Dev sửa (cùng dạng JSON như trên) |
| `BusinessAnalyst/poc-feedback-triage.v1.md` | Phân loại MỖI ghi chú POC theo đường xử lý: sửa TÀI LIỆU (`isRequirementIssue`), sửa THIẾT KẾ màn hình (`isDesignIssue` — gộp/tách màn, chuyển nút, đổi dạng màn, menu; đi vào bản thiết kế UX) hay Dev vá thẳng POC |
| `BusinessAnalyst/poc-feedback-compose.v1.md` | Gom các ghi chú thuộc nhóm "tài liệu" thành MỘT tin nhắn ngôi thứ nhất gửi lại BA |
| `BusinessAnalyst/poc-ui-convention.v1.md` | Chắt lọc các ghi chú thuộc nhóm "chỉnh bản demo" đã sửa xong thành QUY ƯỚC TRÌNH BÀY dùng lại được của dự án — thứ duy nhất chở góp ý giao diện qua một vòng dựng lại POC (xem [workspace-and-poc.md](workspace-and-poc.md#góp-ý-giao-diện-sống-sót-qua-một-vòng-dựng-lại-poc-poc-ui-conventionsjson)) |
| `BusinessAnalyst/requirement-coverage.v5.md` | Cập nhật bản đồ bao phủ yêu cầu và **danh sách câu hỏi** trong MỘT lời gọi, trả **bản vá** (`items` dòng đổi + `questions` câu mới/đổi trỏ bằng `#n` + `dropped`) chứ không trả ảnh chụp — chép lại cả bản đồ mỗi lượt là thứ đẩy output qua mốc timeout của gateway ([vì sao](requirement-flow.md#lượt-distill-trả-bản-vá-không-trả-ảnh-chụp)) — kiêm "giám khảo" của cổng "Write Requirement" (ready suy tất định từ bản đồ, không có prompt readiness riêng). `known` là **mảng chuỗi** — mỗi điều người dùng đã nói một phần tử, chở trạng thái MỚI NHẤT (đính chính thì xoá phần tử cũ), và gánh luôn luật chống bịa của trường `evidence` đã bỏ ([vì sao](requirement-flow.md#known-là-danh-sách-và-không-còn-trường-evidence)). Bốn luật gắn với chốt chặn code: `text` của một câu hỏi phải **hỏi được một điều cụ thể** (câu rỗng nghĩa kiểu *"các quy tắc khác (nếu có)"* và câu tường thuật trạng thái bị `CoverageQuestionGuard` xoá); hai nhóm chốt-bằng-bảng **không có câu hỏi nào**; nhóm còn câu hỏi `MỞ` thì **không được `[RÕ]`** (`CoveragePendingGuard`); và một dòng còn `[RÕ]`/`[MỘT PHẦN]` mà `known` rỗng thì `CoverageKnownLossGuard` trả lại phần đã ghi nhận cũ. Ý TƯỞNG do BA đề xuất chỉ vào `known` khi người dùng tích/đồng ý nó, kèm đuôi *"(BA đề xuất, người dùng đồng ý)"*; ý bị bỏ qua thì không ghi và không sinh câu hỏi (`InterviewPaceRuleTests`). Cách làm cũ mà người dùng chưa nói ứng dụng có giữ hay không mở bằng nhãn `Hiện nay: ` (trừ dòng «Quy trình hiện tại & điểm khó»), nhãn không đẻ câu hỏi; `text` của câu hỏi mang mốc *hiện nay* / *ở ứng dụng mới* (`BAChatTimeFrameRuleTests`) |
| `BusinessAnalyst/organization-context.v2.md` | Khung render bức tranh tổ chức |
| `BusinessAnalyst/organization-context-doc.v1.md` | Cùng bức tranh tổ chức (cùng ba placeholder, cùng cache) qua khung cho bước soạn tài liệu — bỏ phần "cách dùng" của buổi phỏng vấn. Xem [requirement-flow.md](requirement-flow.md#bối-cảnh-tổ-chức-bosch-orgunitsassociates--prompt-ba--tài-liệu--usage) |
| `BusinessAnalyst/organization-facts.v1.md` | Bản tóm SỰ THẬT của hai khối hằng số dưới đây cho AI Design Spec + tài liệu kỹ thuật (`OrganizationContextService.BuildDocumentContextAsync`): phạm vi nhà máy, chỉ email, chỉ SSO, orgUnit/nhân sự từ COMPAS, Admin có sẵn (chỉ vào bảng phân quyền khi bảng đã có). Chép tay từ hai khối kia — sửa một sự thật ở đó thì sửa cả ở đây |
| `BusinessAnalyst/organization-scope.v1.md` | Ranh giới phạm vi: sản phẩm chỉ phục vụ nhà máy Bosch Đồng Nai — cấm BA gợi ý phạm vi vượt nhà máy ("Toàn Bosch Việt Nam"…), cho sẵn thang phạm vi hợp lệ (orgUnit → department → toàn nhà máy, bậc cuối gọi tên là *"toàn bộ nhân viên internal của nhà máy"*). Cùng khối này chốt luôn: **SỐ người dùng không phải câu hỏi mà là hệ quả của phạm vi** — tổng số nhân sự internal và số nhân sự từng department đã nằm trong khối bối cảnh render bên dưới, nên cấm dựng bậc thang đầu người (*"Dưới 500 nhân viên"*, *"Trên 1000 nhân viên"*); vế KHỐI LƯỢNG (bao nhiêu bản ghi/khóa học, mỗi tháng thêm bao nhiêu) thì vẫn hỏi bằng con số, và không ghép chung một chip với vế người dùng (`BAChatUserScaleRuleTests`). Đính vào MỌI lời gọi BA, kể cả khi `OrgUnits` còn trống. Người dùng nói "toàn công ty"/"tất cả nhân viên Bosch" ⇒ hiểu ngầm là toàn nhà máy, ghi nhận và đi tiếp; khối này là hằng số sản phẩm nên KHÔNG được chèn vào câu "mình ghi nhận…" như lời người dùng, cũng không được làm một vế của mâu thuẫn |
| `BusinessAnalyst/organization-platform.v1.md` | Nền tảng đã chốt của nhà máy, bốn ràng buộc cùng hạng. (1) **Chỉ có DUY NHẤT kênh thông báo email** — nhóm "Thông báo / nhắc nhở" chỉ hỏi *ai nhận* và *khi nào*, cấm hỏi "muốn báo qua kênh nào" và cấm gợi ý Teams/SMS/Zalo/push (`BAChatNotificationChannelRuleTests`). (2) **Chỉ đăng nhập bằng SSO qua IdentityServer** với tài khoản Bosch — cấm hỏi cách đăng nhập, kể cả câu nghe rất nghiệp vụ *"mỗi người có cần tài khoản riêng không?"*, và cấm gợi ý tài khoản nội bộ / đăng ký mới / Google / tài khoản dùng chung / tài khoản riêng cho external; vẫn phải hỏi **ai được vào app** (`BAChatLoginRuleTests`). SSO phủ **cả internal lẫn external** — external có tài khoản Bosch và đăng nhập y hệt, không phải ngoại lệ của đăng nhập; chỗ họ khác là **không có bản ghi trong dữ liệu HR**, nên phạm vi người dùng của riêng nhóm đó vẫn phải hỏi. (3) **Danh sách orgUnit và nhân sự của MỌI ứng dụng trong nhà máy đồng bộ tự động từ hệ thống COMPAS** — cấm hỏi *ai quản lý/cập nhật* hai danh mục đó, cấm hỏi *chúng vào ứng dụng bằng đường nào*, cấm chip "HR"/"HRBP"/"Có người tải file lên"/"Nhập tay trong ứng dụng", cấm đưa màn hình quản lý orgUnit/nhân viên vào phạm vi (`BAChatOrgDirectoryRuleTests`). Ngoại lệ này phải có mặt ở cả mục "NGUỒN của dữ liệu" của `requirement-chat.v4.md` và ở `requirement-coverage.v5.md` (cả dòng *Dữ liệu / danh mục chính* lẫn chuẩn cắt ngang "danh mục phải có người quản lý") — BA bị cấm hỏi nên một dòng bị hạ vì chúng sẽ kẹt `[MỘT PHẦN]` vĩnh viễn. Vẫn phải hỏi thứ ứng dụng **tự gắn thêm** lên một orgUnit/một con người (JD do ai soạn/duyệt…) và nhóm **external** không có trong COMPAS. (4) **Mọi ứng dụng có sẵn vai Admin** (khởi tạo khi roll out, toàn bộ quyền, gán vai cho người dùng và chỉnh quyền từng vai) — vai theo vị trí tổ chức suy từ COMPAS, mọi vai khác do Admin gán, nên cấm hỏi *ứng dụng biết ai là <vai> bằng cách nào* / *ai gán vai* / *ai là admin*, cấm đưa màn hình gán vai/phân quyền vào phạm vi; luật bắt buộc hỏi "ai gán" trong checklist vai trò của `requirement-chat.v4.md` đã gỡ, `requirement-coverage.v5.md` không giữ dòng vai trò `[MỘT PHẦN]` vì nó, `permission-matrix-draft.v1.md` cho vai Admin (khi hội thoại có nhắc) phạm vi `all` ở mọi dòng (`BAChatAdminRoleRuleTests`). Vẫn phải hỏi có những vai nào và mỗi vai làm gì. Đính vào MỌI lời gọi BA như khối ranh giới phạm vi; cả bốn là hằng số sản phẩm nên KHÔNG được chèn "qua email"/"đăng nhập bằng SSO"/"đồng bộ từ COMPAS"/"vai do Admin gán" vào câu "mình ghi nhận…" |
| `TechLead/architecture-design[-bosch].v1.md`, `TechLead/code-review.v1.md`, `Developer/poc-preview.v1.md` (và `Developer/poc-preview-spec.v1.md` khi POC ở [định dạng spec](workspace-and-poc.md#định-dạng-spec-đặc-tả-màn-hình-ir) — danh mục khối của nó là `{{block_catalog}}`, sinh từ `PocBlockCatalog`), `Developer/implementation[-bosch].v1.md`, `Developer/bugfix.v1.md`, `Developer/build-fix.v1.md`, `Developer/pull-request.v1.md`, `Tester/testing.v1.md` | Từng bước pipeline theo vai (`{{input}}` = nội dung theo `InputSource`); bản `-bosch` dùng khi `Project.IsUseBoschTemplate`. Hai bản kiến trúc bắt có `## Worked Examples`, `## Demo vs Production` và nhãn `[Business]` cho giả định nghiệp vụ (người duyệt đọc chúng ở [cổng Architecture](delivery-pipeline.md#điều-người-duyệt-phải-biết-trước-khi-bấm-approve)); hai bản hiện thực bắt mỗi ví dụ thành một test và ghi code theo module, mỗi lượt một phần vừa phải, vì một lượt trả lời quá dài dễ bị gateway cắt. Bốn file thiết kế/hiện thực nhắc lại ràng buộc **thông báo chỉ có email** — pipeline KHÔNG nhận khối ngữ cảnh tổ chức, ràng buộc chỉ tới được qua tài liệu nên phải có bản của riêng chúng. Bước Architecture/Implementation còn nhận khối **gói bàn giao POC** (`PocHandoffService.BuildPromptBlock`, nối sau prompt khi bản demo có đặc tả màn hình — xem [workspace-and-poc.md](workspace-and-poc.md#gói-bàn-giao-cho-dev-và-ba-04_implementationhandoff)) |
| `Shared/revision.v1.md` | Khối "Request revision" nối sau prompt gốc của bước |
| `Developer/poc-uat-fix.v1.md` | Khối nối sau prompt POC gốc cho một vòng tự sửa của cổng kịch bản nghiệm thu (`{{failures}}` = các kịch bản UAT còn gãy) — xem [delivery-pipeline.md](delivery-pipeline.md#cổng-kịch-bản-nghiệm-thu-poc-chỉ-tới-tay-người-dùng-khi-bộ-uat-đạt) |
| `Shared/checklist-consolidate.v1.md` | Vòng gộp checklist học được: đọc một bucket (mã `Cn`, trạng thái, số dự án), trả `{groups:[{keep, merge[]}]}` các nhóm mục trùng ý — không viết lại câu nào. Xem [requirement-flow.md](requirement-flow.md#chống-trùng-và-nhiễu-khi-checklist-lớn-dần) |
| `Shared/stage-revision-lesson.v1.md` | Chắt nhận xét ở cổng duyệt thành bài học cho vai đã chạy bước — xem [delivery-pipeline.md](delivery-pipeline.md#học-từ-nhận-xét-ở-cổng-duyệt) |
| `{TechLead,Developer,Tester}/instruction.md` | **System prompt theo vai** — hành vi sâu của agent (loại task nhận được, quy tắc lưu kết quả, ngân sách bước, thứ không được đụng) nằm ở đây; template task chỉ mô tả *việc của bước*. Chỉ ba vai chạy tool nên chỉ ba file: `AgentPromptBuilder` giải `{RoleKey}/instruction.md` và **fail-open về chuỗi rỗng** khi vai không có file (BA và UiUx không chạy qua agent+tool) |
| `Shared/tool-agent-native.v1.md` | Khung prompt chung cho agent chạy tool (bọc `{{instruction}}` của vai + `{{learnedChecklist}}` — bài học vai rút được từ nhận xét của người duyệt) |
| `UiUx/poc-visual-review.v1.md` | Chấm HÌNH ẢNH của POC từ ảnh chụp từng màn hình — lớp bắt lỗi mà soát mã không thấy (màn trống, layout vỡ, chữ đè, nhãn giao diện không phải tiếng Anh, tương phản kém), và — khi spec có §6c — bố cục lệch dạng màn hay nút đặt sai vùng so với bản thiết kế UX; chấm điểm thiết kế từng màn theo thang senior designer (thứ bậc, căn lề, mật độ, nhất quán — `PocDesignScore`) |
| `Eval/judge.v1.md` | LLM-judge chấm điểm eval 1–5 + đối chiếu ĐẠT/TRƯỢT từng dòng tiêu chí |
| `Eval/judge-audit-arbiter.v1.md` | **Trọng tài phân xử** của [kiểm toán trọng tài](supporting-features.md#kiểm-toán-trọng-tài): nhận nguyên văn system prompt + đầu vào của một lượt trọng tài đã log cùng các phán quyết dán nhãn A/B, trả `{verdict, notes}` — `verdict` theo đúng schema của trọng tài đang kiểm toán |
| `Eval/persona.v1.md` | Model đóng vai NGƯỜI DÙNG NGHIỆP VỤ trong scenario eval kiểu `Interview` (đo cả cuộc phỏng vấn, không chỉ một lượt) |
| `Design/poc-shell/` | Nguồn vỏ POC (không phải prompt): `manifest.json`, `shell.html`, `styles/` (token + CSS), `scripts/`, `vendor/` (Bootstrap nhúng tại chỗ), `gallery.html` — `PocShell` ghép thành shell HTML của POC (sidebar/topbar + engine `data-crud-*` + bộ đổi vai **VIEW AS**, hai vùng marker `POC_CONTENT`/`POC_SCRIPT`) — xem [workspace-and-poc.md](workspace-and-poc.md#vỏ-poc-và-design-system) |

### Prompt Studio — sửa runtime, rollback, gắn với eval

Prompt gốc vẫn là file `.md` trong repo, nhưng trước đây sửa prompt là mất bản cũ, muốn đổi phải
deploy, và eval run không biết mình đã đo phiên bản nào. Nay có một lớp PHIÊN BẢN trên DB:

- **`PromptTemplateVersion`**: mỗi lần lưu ở màn hình **Prompt Studio** là một snapshot ĐẦY ĐỦ nội
  dung (không delta — như `ProjectDocumentRevision`), đánh số tăng dần theo `PromptKey`. Lần sửa
  ĐẦU TIÊN chụp thêm nội dung file làm v1 (baseline) nên lịch sử luôn diff được về bản gốc; nội
  dung trùng bản đang dùng thì KHÔNG snapshot. Nhiều nhất MỘT bản `IsActive` mỗi key.
- **Độ phân giải nội dung**: `PromptTemplateService.Get` hỏi `IPromptOverrideProvider`
  (`DbPromptOverrideProvider` — nạp MỌI bản active bằng một query, cache IMemoryCache 30s, các thao
  tác ghi `Invalidate()` nên đổi prompt **có hiệu lực ngay**, không cần deploy/restart). **Fail-open**:
  DB lỗi ⇒ provider trả null ⇒ mọi prompt rơi về nội dung file — app không bao giờ hỏng vì bảng này.
  `GetFileContent` luôn đọc file (baseline cho Studio). Danh mục file quét bởi `PromptFileCatalog`
  (Services/Prompts — đổi tên từ `EvalPromptCatalog` vì giờ Studio cũng dùng).
- **UI (Controllers/PromptsController + Views/Prompts)**: danh sách template (nguồn đang dùng:
  File / DB v{n}) nằm ở tab **Prompts** của màn Agents (`Views/Agents/_PromptList.cshtml`), trang chi tiết (editor + "Lưu & kích hoạt", lịch sử, "Kích hoạt" rollback,
  "Quay về file"), trang **Diff** giữa hai mốc (mốc `0` = file; tái dùng `DocumentDiffService` +
  style diff của doc-history). Mọi thao tác ghi vào **Audit Log** (category `Prompt`).
  Cùng controller có `PocGallery` (chỉ đọc): trang gallery của design system POC ghép từ
  `Design/poc-shell/` — xem [workspace-and-poc.md](workspace-and-poc.md#vỏ-poc-và-design-system).
- **Gắn với eval**: `EvalRunnerService` hỏi provider trước khi chạy từng scenario và snapshot
  `EvalResult.PromptVersionId/PromptVersionNumber` (Guid + số, **không FK** — như mọi tham chiếu
  eval khác; null = nội dung file). Chi tiết run hiển thị "prompt v{n}/file" từng kết quả; màn so
  sánh 2 run gắn nhãn phiên bản mỗi bên (cùng nhãn = so MODEL, khác nhãn = so PROMPT); trang chi
  tiết template có bảng **"Điểm eval theo phiên bản"** (gộp điểm judge theo `PromptVersionNumber`)
  — nhìn một bảng là biết phiên bản nào tốt hơn.
- **Export/Import**: mỗi phiên bản tải được về file `.md` (tên mang số phiên bản, vd
  `requirement-chat.v3.db-v2.md`) để đồng bộ ngược bản đã "chín" về repo; chiều ngược lại nút "Nạp
  từ file" đổ nội dung một file `.md` vào editor (client-side) rồi Lưu như một lần sửa bình thường.
- Phân quyền: dùng chung quyền màn Agents — xem `AgentsView`, sửa/kích hoạt/quay về file cần `AgentsManage`
  (Prompt Studio đã gộp vào màn Agents, `PermissionCatalog` không có ô riêng). Sửa prompt đổi hành vi AI
  ngay nên chỉ giao `AgentsManage` cho role tin cậy.
