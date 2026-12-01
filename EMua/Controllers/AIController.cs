using System;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using EMua.Models.AI;
using EMua.Services.AI;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace EMua.Controllers
{
    public class AIController : Controller
    {
        private readonly DomainClassifier _domainClassifier;
        private readonly AIServiceOrchestrator _aiOrchestrator;
        private readonly RecommendationService _recommendationService;
        private readonly EntityExtractor _entityExtractor;
        private readonly RecommendationScoringEngine _scoringEngine;
        private readonly OrderTrackingAssistant _orderTracking;
        private readonly ILogger<AIController> _logger;

        public AIController(
            DomainClassifier domainClassifier,
            AIServiceOrchestrator aiOrchestrator,
            RecommendationService recommendationService,
            EntityExtractor entityExtractor,
            RecommendationScoringEngine scoringEngine,
            OrderTrackingAssistant orderTracking,
            ILogger<AIController> logger)
        {
            _domainClassifier = domainClassifier;
            _aiOrchestrator = aiOrchestrator;
            _recommendationService = recommendationService;
            _entityExtractor = entityExtractor;
            _scoringEngine = scoringEngine;
            _orderTracking = orderTracking;
            _logger = logger;
        }

        [HttpPost]
        public async Task<IActionResult> Chat(
            [FromBody] ChatRequest? request,
            System.Threading.CancellationToken cancellationToken)
        {
            if (request == null ||
                string.IsNullOrWhiteSpace(request.Message))
            {
                return BadRequest(new
                {
                    message = "Vui lòng nhập câu hỏi."
                });
            }

            var (isSafe, sanitizedMsg, rejectionMsg) = PromptSecurityGuard.ValidateAndSanitize(request.Message);
            if (!isSafe)
            {
                return BadRequest(new
                {
                    domain = "Security",
                    message = rejectionMsg,
                    isLimitReached = false
                });
            }
            request.Message = sanitizedMsg;

            var totalTimer = System.Diagnostics.Stopwatch.StartNew();

            // 0a. Hỏi về tình trạng đơn hàng/giao hàng của chính khách: trả lời bằng dữ liệu THẬT trong DB.
            // Không đưa cho AI (AI không có dữ liệu đơn, sẽ đoán sai) và không bị bộ phân loại chủ đề từ chối nhầm.
            if (OrderTrackingAssistant.IsOrderTrackingQuery(request.Message))
            {
                try
                {
                    int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var currentUserId);
                    var tracking = await _orderTracking.AnswerAsync(currentUserId, request.Message, cancellationToken);
                    _logger.LogInformation("EMUA AI: Tra cứu đơn hàng trực tiếp từ DB trong {TotalMs} ms.", totalTimer.ElapsedMilliseconds);
                    return Json(new
                    {
                        domain = "Order",
                        message = tracking.Message,
                        products = new List<ChatProductItemDto>(),
                        isLimitReached = false
                    });
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return new EmptyResult();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "EMUA AI: Lỗi tra cứu đơn hàng.");
                    return StatusCode(500, new
                    {
                        domain = "Order",
                        message = "Mình chưa tra cứu được đơn hàng lúc này. Bạn vui lòng xem trong mục Đơn hàng của tôi hoặc thử lại sau nhé.",
                        errorCode = "ORDER_LOOKUP_ERROR",
                        isLimitReached = false
                    });
                }
            }

            // 0. Đọc ngữ cảnh phiên chat hiện tại từ Session
            const string sessionKey = "EMUA_CHAT_SESSION_CONTEXT";
            ChatConversationState? chatState = null;
            try
            {
                var sessionData = HttpContext.Session.GetString(sessionKey);
                if (!string.IsNullOrWhiteSpace(sessionData))
                {
                    chatState = System.Text.Json.JsonSerializer.Deserialize<ChatConversationState>(sessionData);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "EMUA AI: Không thể đọc ngữ cảnh phiên chat từ Session.");
            }
            chatState ??= new ChatConversationState();

            // Kiểm tra câu hỏi tiếp nối sản phẩm HOẶC điều chỉnh nhu cầu đa lượt trong ConversationContext
            var hasActiveProduct = chatState.LastProductId.HasValue || chatState.LastProducts.Any();
            var isFollowUp = hasActiveProduct && RecommendationService.IsFollowUpQuery(request.Message);
            var isProfileRefinement = chatState.Context?.ActiveProfile != null && IsProfileRefinementQuery(request.Message);

            // 1. Phân loại câu hỏi
            DomainPrediction prediction;
            try
            {
                var classifyTimer = System.Diagnostics.Stopwatch.StartNew();
                prediction = _domainClassifier.Predict(request.Message);
                classifyTimer.Stop();

                // Nếu là câu hỏi tiếp nối trong phiên chat công nghệ hoặc tương tác thông thường, bỏ qua từ chối nhầm
                var isCommonInteraction = IsCommonStoreInteraction(request.Message);
                if ((isFollowUp || isProfileRefinement || isCommonInteraction) && !prediction.IsTechnology)
                {
                    prediction = new DomainPrediction { IsTechnology = true };
                }

                _logger.LogInformation(
                    "EMUA AI: [Bước 1/4] Phân loại câu hỏi mất {ElapsedMs} ms. Kết quả: {IsTechnology}. Tiếp nối: {IsFollowUp}",
                    classifyTimer.ElapsedMilliseconds,
                    prediction.IsTechnology,
                    isFollowUp);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "EMUA AI: Lỗi phân loại câu hỏi.");
                return StatusCode(500, new
                {
                    domain = "Technology",
                    message = "Hệ thống phân loại đang gặp sự cố. Bạn vui lòng thử lại sau.",
                    errorCode = "CLASSIFICATION_ERROR",
                    isLimitReached = false
                });
            }

            if (!prediction.IsTechnology)
            {
                totalTimer.Stop();
                return Json(new
                {
                    domain = "NonTechnology",
                    message =
                        "Tôi là trợ lý công nghệ của EMUA. " +
                        "Tôi chỉ hỗ trợ các câu hỏi liên quan đến " +
                        "công nghệ, thiết bị và sản phẩm tại EMUA.",
                    isLimitReached = false
                });
            }

            // 2. Trả lời trực tiếp từ Supabase cho câu hỏi tiếp nối về thông số/giá/tồn kho (không cần gọi Gemini)
            if (isFollowUp && hasActiveProduct)
            {
                var targetProductId = chatState.LastProductId;
                if (chatState.LastProducts.Any())
                {
                    var qLower = request.Message.ToLowerInvariant();
                    if ((qLower.Contains("thứ 2") || qLower.Contains("thứ hai") || qLower.Contains("máy 2")) && chatState.LastProducts.Count >= 2)
                    {
                        targetProductId = chatState.LastProducts[1].Id;
                    }
                    else if ((qLower.Contains("thứ 3") || qLower.Contains("thứ ba") || qLower.Contains("máy 3")) && chatState.LastProducts.Count >= 3)
                    {
                        targetProductId = chatState.LastProducts[2].Id;
                    }
                    else if (!targetProductId.HasValue)
                    {
                        targetProductId = chatState.LastProducts[0].Id;
                    }
                }

                if (targetProductId.HasValue)
                {
                    var (handled, directAnswer, directProduct) = await _recommendationService.TryGetDirectProductAnswerAsync(
                        targetProductId.Value,
                        request.Message,
                        cancellationToken);

                    if (handled && directProduct != null)
                    {
                        var directCulture = System.Globalization.CultureInfo.GetCultureInfo("vi-VN");
                        var verifiedDirect = new List<ChatProductItemDto>
                        {
                            new ChatProductItemDto(
                                directProduct.Id,
                                directProduct.Name,
                                (directProduct.MinPrice ?? 0m).ToString("N0", directCulture) + " VNĐ",
                                directProduct.InStock,
                                directProduct.ImageUrl,
                                directProduct.DetailUrl
                            )
                        };

                        chatState.LastProductId = directProduct.Id;
                        chatState.LastProducts = new List<ProductRecommendationDto> { directProduct };
                        chatState.LastUpdatedAt = DateTimeOffset.UtcNow;
                        try
                        {
                            HttpContext.Session.SetString(sessionKey, System.Text.Json.JsonSerializer.Serialize(chatState));
                        }
                        catch { }

                        totalTimer.Stop();
                        _logger.LogInformation(
                            "EMUA AI: Câu hỏi tiếp nối về sản phẩm #{Id}. Trả lời trực tiếp từ Supabase trong {TotalMs} ms.",
                            targetProductId.Value,
                            totalTimer.ElapsedMilliseconds);

                        return Json(new
                        {
                            domain = "Technology",
                            message = directAnswer,
                            products = verifiedDirect,
                            isLimitReached = false
                        });
                    }
                }
            }

            // 3. Truy vấn Supabase cho câu hỏi tìm kiếm mới hoặc điều chỉnh nhu cầu đa lượt
            var isShopping = isFollowUp || isProfileRefinement || RecommendationService.IsShoppingQuery(request.Message);
            string productContext;
            List<ProductRecommendationDto> recommendedProducts;
            decimal? lowestExistingPrice;
            ShoppingProfile? activeTurnProfile = null;
            SmartAdvisorResponse? engineResult = null;

            try
            {
                var dbTimer = System.Diagnostics.Stopwatch.StartNew();
                productContext = "";
                recommendedProducts = new List<ProductRecommendationDto>();
                lowestExistingPrice = null;

                // Sử dụng Scoring Engine + ConversationContext cho câu hỏi tư vấn mới hoặc thay đổi điều kiện (ngân sách/thương hiệu/mục đích)
                if (isShopping && !isFollowUp)
                {
                    var profile = MergeConversationalProfile(
                        isProfileRefinement ? chatState.Context?.ActiveProfile : null,
                        request.Message,
                        _entityExtractor);

                    if (profile.ProductCategory != "All" || profile.PrimaryPurpose != "General")
                    {
                        activeTurnProfile = profile;
                        engineResult = await _scoringEngine.EvaluateAsync(profile, allowNearBudgetFallback: true, cancellationToken);
                        lowestExistingPrice = engineResult.LowestCategoryPrice;

                        if (engineResult.ExactMatches.Count > 0)
                        {
                            recommendedProducts = engineResult.ExactMatches.Select(p => new ProductRecommendationDto(
                                Id: p.ProductId,
                                Name: p.ProductName,
                                MinPrice: p.RecommendedVariant.Price,
                                InStock: p.TotalStock > 0,
                                ImageUrl: p.ImageUrl,
                                DetailUrl: p.DetailUrl,
                                Description: string.Join(" • ", p.Strengths.Take(2)),
                                Specs: $"Điểm phù hợp: {p.Score.TotalScore:0.0}/100 | Dữ liệu: {p.DataCompletenessPercent:0}% | CPU: {p.Specs.CpuModel ?? "N/A"}, RAM: {(p.Specs.RamGb.HasValue ? p.Specs.RamGb + "GB" : "N/A")}"
                            )).ToList();

                            var sbCtx = new System.Text.StringBuilder();
                            foreach (var sp in engineResult.ExactMatches)
                            {
                                sbCtx.AppendLine($"- [{sp.CategoryName}] {sp.ProductName} ({sp.RecommendedVariant.Label}) | Giá: {sp.RecommendedVariant.Price:N0}đ | Điểm phù hợp: {sp.Score.TotalScore:0.0}/100 | Đáp ứng: {string.Join("; ", sp.MetRequirements.Take(3))}");
                            }
                            productContext = sbCtx.ToString();
                        }
                        else
                        {
                            // NoExactMatch: Không rơi về legacy keyword search để tránh trả nhầm phụ kiện / vượt ngân sách!
                            var sbNoMatch = new System.Text.StringBuilder();
                            sbNoMatch.AppendLine("[KẾT QUẢ KIỂM TRA RÀNG BUỘC KHO EMUA — KHÔNG CÓ SẢN PHẨM ĐẠT ĐỦ 100% ĐIỀU KIỆN]:");
                            sbNoMatch.AppendLine(engineResult.ExecutiveSummary);
                            if (profile.ConflictsDetected.Count > 0)
                            {
                                sbNoMatch.AppendLine("Mâu thuẫn nhu cầu phát hiện: " + string.Join(" | ", profile.ConflictsDetected));
                            }
                            if (profile.ClarificationQuestions.Count > 0)
                            {
                                sbNoMatch.AppendLine("Cần hỏi lại khách: " + profile.ClarificationQuestions[0]);
                            }
                            if (engineResult.AlternativeMatches.Count > 0)
                            {
                                sbNoMatch.AppendLine("Phương án thay thế tham khảo (chưa đạt đủ điều kiện gốc):");
                                foreach (var alt in engineResult.AlternativeMatches.Take(2))
                                {
                                    sbNoMatch.AppendLine($"• {alt.ProductName} ({alt.RecommendedVariant.Price:N0}đ) — Chưa đạt: {string.Join("; ", alt.UnmetRequirements.Take(2))}");
                                }
                            }
                            productContext = sbNoMatch.ToString();
                        }
                    }
                }

                // Chỉ dùng keyword lookup cũ khi Scoring Engine chưa áp dụng (ví dụ hỏi đích danh tên model không nêu danh mục/mục đích)
                if (activeTurnProfile == null && recommendedProducts.Count == 0 && string.IsNullOrWhiteSpace(productContext))
                {
                    (productContext, recommendedProducts, lowestExistingPrice) =
                        await _recommendationService
                            .GetProductRecommendationsAsync(request.Message, cancellationToken);
                }

                dbTimer.Stop();

                // Nếu là câu hỏi tiếp nối và truy vấn từ khóa mới không có sản phẩm, dùng ngữ cảnh sản phẩm từ phiên trước
                if (isFollowUp && recommendedProducts.Count == 0 && chatState.LastProducts.Any())
                {
                    recommendedProducts = chatState.LastProducts;
                    lowestExistingPrice ??= chatState.LastLowestPrice;

                    var sbContext = new System.Text.StringBuilder();
                    sbContext.AppendLine("[SẢN PHẨM KHÁCH HÀNG ĐANG QUAN TÂM TRONG PHIÊN CHAT HIỆN TẠI]:");
                    foreach (var p in chatState.LastProducts.Take(3))
                    {
                        sbContext.AppendLine($"• Tên: {p.Name} | Giá từ: {(p.MinPrice ?? 0m):N0} VNĐ | Thông số kỹ thuật: {p.Specs} | Mô tả: {p.Description}");
                    }
                    productContext = sbContext.ToString();
                }

                _logger.LogInformation(
                    "EMUA AI: [Bước 2/4] Ý định mua sắm: {IsShopping}. Tiếp nối: {IsFollowUp}. Truy vấn Supabase mất {ElapsedMs} ms. Số sản phẩm: {Count}.",
                    isShopping,
                    isFollowUp,
                    dbTimer.ElapsedMilliseconds,
                    recommendedProducts.Count);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new EmptyResult();
            }
            catch (Exception dbEx)
            {
                _logger.LogError(dbEx, "EMUA AI: Lỗi truy vấn cơ sở dữ liệu Supabase.");
                return StatusCode(500, new
                {
                    domain = "Technology",
                    message = "Không thể kết nối đến cơ sở dữ liệu sản phẩm. Bạn vui lòng thử lại sau.",
                    errorCode = "DB_QUERY_ERROR",
                    isLimitReached = false
                });
            }

            var culture = System.Globalization.CultureInfo.GetCultureInfo("vi-VN");
            var budget = activeTurnProfile != null
                ? new BudgetInfo(activeTurnProfile.MinBudget, activeTurnProfile.OriginalMaxBudget ?? activeTurnProfile.MaxBudget, "")
                : (RecommendationService.ExtractBudget(request.Message) ?? (isFollowUp ? chatState.LastBudget : null));

            // Hậu kiểm tra: Lọc sản phẩm thỏa mãn điều kiện ngân sách và tồn kho
            var verifiedProducts = isShopping
                ? recommendedProducts
                    .Where(p => p.InStock && p.MinPrice.HasValue && p.MinPrice.Value > 0)
                    .Where(p => budget == null || (!budget.MaxPrice.HasValue || (p.MinPrice.HasValue && p.MinPrice.Value <= budget.MaxPrice.Value)))
                    .Where(p => budget == null || (!budget.MinPrice.HasValue || (p.MinPrice.HasValue && p.MinPrice.Value >= budget.MinPrice.Value)))
                    .Take(isFollowUp ? 1 : 3)
                    .Select(p => new ChatProductItemDto(
                        p.Id,
                        p.Name,
                        (p.MinPrice ?? 0m).ToString("N0", culture) + " VNĐ",
                        p.InStock,
                        p.ImageUrl,
                        p.DetailUrl
                    )).ToList()
                : new List<ChatProductItemDto>();

            var promptWithContext = string.IsNullOrWhiteSpace(productContext)
                ? request.Message
                : $@"{AIPrompts.StoreContextHeader}
{productContext}

[CÂU HỎI CỦA KHÁCH HÀNG]
{request.Message}";

            // 3. Gọi AI với cơ chế fallback thông minh: Gemini → Groq → Supabase
            _logger.LogInformation(
                "EMUA AI: [Bước 3/4] Gọi AI (Gemini → Groq). Độ dài prompt: {Length} ký tự.",
                promptWithContext.Length);

            var geminiTimer = System.Diagnostics.Stopwatch.StartNew();
            string answer;

            try
            {
                answer = await _aiOrchestrator.AskAsync(promptWithContext, cancellationToken);
                geminiTimer.Stop();
                _logger.LogInformation(
                    "EMUA AI: [Bước 3/4] AI ({Provider}) trả lời thành công sau {ElapsedMs} ms.",
                    _aiOrchestrator.LastUsedProvider,
                    geminiTimer.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new EmptyResult();
            }
            catch (Exception ex)
            {
                // Mọi lỗi AI (hết quota, timeout, thiếu cấu hình, lỗi provider...) đều rơi về câu trả lời từ DB,
                // thay vì để khách thấy lỗi 500.
                geminiTimer.Stop();
                _logger.LogWarning(
                    ex,
                    "EMUA AI: AI không phản hồi được ({ExType}) sau {ElapsedMs} ms. Kích hoạt fallback Supabase.",
                    ex.GetType().Name,
                    geminiTimer.ElapsedMilliseconds);

                answer = engineResult != null && engineResult.ExactMatches.Count == 0
                    ? BuildNoExactMatchChatAnswer(engineResult)
                    : GenerateFallbackAnswer(request.Message, isShopping, isFollowUp, verifiedProducts, recommendedProducts, budget, lowestExistingPrice);
            }

            // Cập nhật lại ConversationContext & Session ngữ cảnh
            if (activeTurnProfile != null && chatState?.Context != null)
            {
                chatState.Context.ActiveProfile = activeTurnProfile;
                chatState.Context.ConfirmedConstraints = activeTurnProfile.MandatoryConstraints.Select(c => $"{c.Label}: {c.ExpectedValue}").ToList();
                chatState.Context.TurnCount++;
                chatState.Context.UpdatedAt = DateTimeOffset.UtcNow;
                chatState.Context.LastSuggestedProductIds = recommendedProducts.Select(p => p.Id).ToList();
                chatState.Context.FocusedProductId = recommendedProducts.FirstOrDefault()?.Id;
            }

            if (chatState != null && (recommendedProducts.Any() || activeTurnProfile != null) && !isFollowUp)
            {
                chatState.LastProductId = verifiedProducts.FirstOrDefault()?.id ?? recommendedProducts.FirstOrDefault()?.Id;
                chatState.LastProducts = recommendedProducts;
                chatState.LastBudget = budget;
                chatState.LastLowestPrice = lowestExistingPrice;
                chatState.LastQuery = request.Message;
                chatState.LastUpdatedAt = DateTimeOffset.UtcNow;
                try
                {
                    HttpContext.Session.SetString(sessionKey, System.Text.Json.JsonSerializer.Serialize(chatState));
                }
                catch { }
            }
            else if (chatState != null && isFollowUp && verifiedProducts.Any())
            {
                chatState.LastProductId = verifiedProducts.First().id;
                chatState.LastUpdatedAt = DateTimeOffset.UtcNow;
                try
                {
                    HttpContext.Session.SetString(sessionKey, System.Text.Json.JsonSerializer.Serialize(chatState));
                }
                catch { }
            }

            totalTimer.Stop();
            _logger.LogInformation(
                "EMUA AI: [Bước 4/4] Hoàn thành toàn bộ xử lý trong {TotalMs} ms.",
                totalTimer.ElapsedMilliseconds);

            return Json(new
            {
                domain = "Technology",
                message = answer,
                products = verifiedProducts,
                isLimitReached = false
            });
        }

        private static string GenerateFallbackAnswer(
            string message,
            bool isShopping,
            bool isFollowUp,
            System.Collections.Generic.List<ChatProductItemDto> verifiedProducts,
            System.Collections.Generic.List<ProductRecommendationDto> recommendedProducts,
            BudgetInfo? budget,
            decimal? lowestExistingPrice)
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo("vi-VN");

            // 0. Trường hợp câu hỏi tiếp nối về sản phẩm đã đề xuất trong phiên chat
            if (isFollowUp && verifiedProducts.Count > 0)
            {
                var targetProduct = verifiedProducts.First();
                var targetDto = recommendedProducts.FirstOrDefault(p => p.Id == targetProduct.id);
                return GenerateFollowUpAnswer(message, targetProduct, targetDto);
            }

            // 1. Nhu cầu mua sắm và tìm thấy sản phẩm phù hợp trong kho
            if (isShopping && verifiedProducts.Count > 0)
            {
                var sb = new System.Text.StringBuilder();
                if (budget != null)
                {
                    sb.AppendLine($"Dạ chào bạn! Với tầm ngân sách {budget.RawDescription}, EMUA xin gợi ý {verifiedProducts.Count} mẫu sản phẩm chính hãng, còn hàng thực tế tại cửa hàng với mức giá tốt nhất:");
                }
                else
                {
                    sb.AppendLine($"Dạ chào bạn! EMUA xin gợi ý {verifiedProducts.Count} mẫu sản phẩm nổi bật, chính hãng và đang sẵn hàng tại cửa hàng phù hợp với nhu cầu của bạn:");
                }

                foreach (var p in verifiedProducts)
                {
                    sb.AppendLine($"• {p.name} — Giá: {p.price} (Còn hàng)");
                }

                sb.Append("Bạn có thể bấm vào thẻ sản phẩm bên dưới để xem chi tiết cấu hình và ưu đãi nhé!");
                return sb.ToString();
            }

            // 2. Nhu cầu mua sắm nhưng KHÔNG có sản phẩm nào thỏa mãn trong kho
            if (isShopping && verifiedProducts.Count == 0)
            {
                if (budget != null)
                {
                    var lowestStr = lowestExistingPrice.HasValue && lowestExistingPrice.Value > 0
                        ? $" Mẫu sản phẩm thuộc nhóm này có giá tốt nhất hiện tại của EMUA khởi điểm từ {lowestExistingPrice.Value.ToString("N0", culture)} VNĐ."
                        : "";

                    return $"Dạ hiện tại hệ thống cửa hàng EMUA chưa có mẫu sản phẩm nào còn hàng trong tầm ngân sách {budget.RawDescription}.{lowestStr} Bạn có muốn điều chỉnh thêm ngân sách hoặc tham khảo chính sách trả góp 0% tại EMUA không ạ?";
                }

                return "Dạ hiện tại EMUA chưa có mẫu sản phẩm nào còn hàng phù hợp chính xác với yêu cầu này trong kho. Bạn có thể cho EMUA biết thêm về nhu cầu sử dụng hoặc tầm ngân sách dự kiến để nhân viên hỗ trợ gợi ý dòng máy phù hợp nhất nhé!";
            }

            // 3. Câu hỏi KHÔNG liên quan đến mua sắm
            var q = (message ?? "").ToLowerInvariant();

            // Địa chỉ, showroom, giờ mở cửa, liên hệ
            if (q.Contains("địa chỉ") || q.Contains("ở đâu") || q.Contains("mở cửa") ||
                q.Contains("liên hệ") || q.Contains("hotline") || q.Contains("số điện thoại") ||
                q.Contains("sđt") || q.Contains("showroom") || q.Contains("chi nhánh"))
            {
                return "Dạ showroom EMUA mở cửa từ 8:00 đến 21:30 tất cả các ngày trong tuần. Bạn có thể ghé trực tiếp showroom để trải nghiệm sản phẩm hoặc liên hệ hotline cửa hàng qua trang Liên hệ để được nhân viên hỗ trợ chu đáo nhất nhé!";
            }

            // Bảo hành, đổi trả, chính sách
            if (q.Contains("bảo hành") || q.Contains("đổi trả") || q.Contains("chính sách") ||
                q.Contains("trả hàng") || q.Contains("hoàn tiền") || q.Contains("lỗi"))
            {
                return "Dạ chính sách tại EMUA hỗ trợ 1 đổi 1 trong vòng 7 ngày đầu nếu có lỗi phần cứng từ nhà sản xuất, bảo hành chính hãng từ 12 đến 24 tháng theo từng dòng sản phẩm. Bạn có thể xem chi tiết tại mục Chính sách bảo hành của website nhé!";
            }

            // Chào hỏi, cảm ơn
            if (q.Contains("chào") || TextMatch.HasWord(q, "hello") || TextMatch.HasWord(q, "hi") ||
                q.Contains("cảm ơn") || q.Contains("thanks") || q.Contains("bạn là ai"))
            {
                return "Dạ em chào bạn! Em là trợ lý của EMUA. Em có thể hỗ trợ tư vấn các dòng laptop, điện thoại, thiết bị công nghệ chính hãng hoặc giải đáp thông tin mua hàng. Bạn đang quan tâm đến sản phẩm nào tại EMUA ạ?";
            }

            // Câu hỏi công nghệ hoặc thắc mắc khác
            return "Dạ hiện tại hệ thống AI tư vấn đang tạm thời bận hoặc vượt giới hạn xử lý. Để được giải đáp nhanh và chi tiết nhất về thắc mắc này, bạn có thể nhắn tin trực tiếp với nhân viên hỗ trợ EMUA qua trang Liên hệ nhé!";
        }

        private static bool IsCommonStoreInteraction(string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            var q = message.Trim().ToLowerInvariant();
            return q.Contains("chào") || TextMatch.HasWord(q, "hello") || TextMatch.HasWord(q, "hi") ||
                   q.Contains("cảm ơn") || q.Contains("thanks") || q.Contains("bạn là ai") ||
                   q.Contains("địa chỉ") || q.Contains("ở đâu") || q.Contains("mở cửa") ||
                   q.Contains("liên hệ") || q.Contains("hotline") || q.Contains("sđt") ||
                   q.Contains("bảo hành") || q.Contains("đổi trả") || q.Contains("chính sách");
        }

        private static string GenerateFollowUpAnswer(
            string message,
            ChatProductItemDto product,
            ProductRecommendationDto? productDto)
        {
            var q = (message ?? "").ToLowerInvariant();
            var sb = new System.Text.StringBuilder();
            var specs = productDto?.Specs ?? "";
            var desc = productDto?.Description ?? "";
            var fullInfo = $"{specs} {desc}".ToLowerInvariant();

            // 0. Nhu cầu học Trí tuệ nhân tạo (AI) / Machine Learning / Data Science
            if (q.Contains("học ai") || q.Contains("trí tuệ nhân tạo") || q.Contains("máy học") ||
                q.Contains("machine learning") || q.Contains("deep learning") || q.Contains("data science") ||
                q.Contains("khoa học dữ liệu") || (TextMatch.HasWord(q, "ai") && (q.Contains("ổn không") || q.Contains("được không") || q.Contains("phù hợp") || q.Contains("mượt không"))))
            {
                bool has16GbOrMore = fullInfo.Contains("16gb") || fullInfo.Contains("16 gb") || fullInfo.Contains("32gb") || fullInfo.Contains("32 gb");
                bool has8Gb = fullInfo.Contains("8gb") || fullInfo.Contains("8 gb");
                bool hasDedicatedGpu = fullInfo.Contains("rtx") || fullInfo.Contains("gtx") || fullInfo.Contains("geforce") || fullInfo.Contains("radeon rx");

                sb.AppendLine($"Dạ đối với nhu cầu học ngành Trí tuệ nhân tạo (AI) và Khoa học dữ liệu, mẫu **{product.name}** là một lựa chọn {(has16GbOrMore ? "**rất tốt và phù hợp**" : "**đáp ứng tốt giai đoạn đầu**")} bạn nhé!");

                if (!string.IsNullOrWhiteSpace(specs))
                {
                    sb.AppendLine($"• Cấu hình phần cứng từ cửa hàng: {specs}");
                }

                if (has16GbOrMore)
                {
                    sb.AppendLine("• Đánh giá RAM: Dung lượng RAM 16GB trở lên giúp bạn thoải mái load các tập dữ liệu (dataset), chạy các mô hình Machine Learning, xử lý dữ liệu với thư viện Python (Pandas, NumPy, Scikit-learn) và chạy mượt mà Jupyter Notebook/VS Code.");
                }
                else if (has8Gb)
                {
                    sb.AppendLine("• Đánh giá RAM: Dung lượng 8GB RAM đáp ứng tốt các môn học thuật toán, lập trình Python và kiến thức nền tảng. Khi học lên các môn chuyên sâu về Deep Learning với tập dữ liệu lớn, bạn có thể cân nhắc nâng cấp thêm RAM hoặc kết hợp huấn luyện trên nền tảng đám mây (Google Colab, Kaggle).");
                }

                if (hasDedicatedGpu)
                {
                    sb.AppendLine("• Card đồ họa (GPU): Máy trang bị card đồ họa rời giúp tăng tốc độ huấn luyện mô hình mạng nơ-ron (Neural Networks) trên môi trường CUDA rất hiệu quả.");
                }
                else
                {
                    sb.AppendLine("• Khả năng huấn luyện: Đối với các mô hình Deep Learning phức tạp đòi hỏi GPU hạng nặng, sinh viên thường huấn luyện trên môi trường Cloud (Google Colab, Azure), do đó CPU mạnh mẽ và RAM ổn định của máy hoàn toàn phục vụ trọn vẹn chương trình học tập.");
                }

                sb.Append("Bạn có thể bấm vào thẻ sản phẩm bên dưới để xem đầy đủ thông số chi tiết và ưu đãi tại EMUA nhé!");
                return sb.ToString();
            }

            // 1. Nhu cầu lập trình / code / IT / chạy máy ảo
            if (q.Contains("lập trình") || q.Contains("code") || q.Contains("coder") ||
                TextMatch.HasWord(q, "it") || q.Contains("visual studio") || TextMatch.HasWord(q, "dev") || q.Contains("máy ảo"))
            {
                bool has16Gb = fullInfo.Contains("16gb") || fullInfo.Contains("16 gb") || fullInfo.Contains("32gb");
                bool has8Gb = fullInfo.Contains("8gb") || fullInfo.Contains("8 gb");

                sb.AppendLine($"Dạ với nhu cầu học tập và làm việc lập trình, mẫu **{product.name}** dùng **hoàn toàn ổn định và phù hợp** bạn nhé!");

                if (!string.IsNullOrWhiteSpace(specs))
                {
                    sb.AppendLine($"• Thông số kỹ thuật từ cửa hàng: {specs}");
                }

                if (has16Gb)
                {
                    sb.AppendLine("• Đánh giá cấu hình: Dung lượng RAM 16GB cùng ổ cứng SSD tốc độ cao giúp máy đa nhiệm cực kỳ mượt mà khi bạn mở nhiều tab tra cứu tài liệu, chạy đồng thời VS Code, PyCharm, Visual Studio hoặc build dự án.");
                }
                else if (has8Gb)
                {
                    sb.AppendLine("• Đánh giá cấu hình: Máy đáp ứng tốt các tác vụ lập trình Web, Python, C++, thuật toán và phần mềm thông thường. Nếu sau này bạn có nhu cầu chạy máy ảo Docker nặng, bạn có thể cân nhắc nâng cấp thêm RAM để tối ưu nhất.");
                }
                else
                {
                    sb.AppendLine("• Đánh giá cấu hình: Cấu hình của máy đáp ứng tốt các công cụ lập trình cơ bản và học tập công nghệ thông tin.");
                }

                if (string.IsNullOrWhiteSpace(specs))
                {
                    sb.AppendLine("• Lưu ý: Do hệ thống chưa có bảng thông số kỹ thuật chi tiết của mã này trong kho dữ liệu, bạn vui lòng bấm 'Xem sản phẩm' bên dưới để xem catalogue đầy đủ từ nhà sản xuất nhé!");
                }

                sb.Append("Bạn có thể bấm vào thẻ sản phẩm bên dưới để xem chi tiết hoặc đặt mua nhé!");
                return sb.ToString();
            }

            // 2. Chơi game / Gaming
            if (q.Contains("chơi game") || q.Contains("gaming") || q.Contains("game") ||
                q.Contains("fifa") || TextMatch.HasWord(q, "lol") || q.Contains("valorant") || q.Contains("genshin"))
            {
                bool hasGpu = fullInfo.Contains("rtx") || fullInfo.Contains("gtx") || fullInfo.Contains("geforce") || fullInfo.Contains("radeon rx");
                if (hasGpu)
                {
                    sb.AppendLine($"Dạ mẫu **{product.name}** trang bị card đồ họa chuyên dụng, hoàn toàn chiến mượt các tựa game eSports (LOL, FO4, Valorant) và game 3D ở mức thiết lập đồ họa thích hợp.");
                }
                else
                {
                    sb.AppendLine($"Dạ mẫu **{product.name}** là dòng máy mỏng nhẹ văn phòng/học tập với card đồ họa tích hợp. Máy có thể giải trí tốt các tựa game nhẹ (như Liên Minh Huyền Thoại, CS:GO, FO4 ở cấu hình vừa phải), nhưng không chuyên dụng để cày các tựa game 3D hạng nặng (AAA).");
                }

                if (!string.IsNullOrWhiteSpace(specs))
                {
                    sb.AppendLine($"• Cấu hình tham khảo: {specs}");
                }
                sb.Append("Bạn có thể bấm vào thẻ sản phẩm bên dưới để xem chi tiết nhé!");
                return sb.ToString();
            }

            // 3. Đồ họa / Thiết kế
            if (q.Contains("đồ họa") || q.Contains("photoshop") || q.Contains("illustrator") ||
                q.Contains("premiere") || q.Contains("canva") || q.Contains("render") || q.Contains("autocad"))
            {
                sb.AppendLine($"Dạ mẫu **{product.name}** đáp ứng rất tốt các tác vụ thiết kế 2D (Photoshop, Illustrator, Canva, chỉnh sửa ảnh/video cơ bản).");
                sb.AppendLine("Với nhu cầu dựng phim 4K chuyên nghiệp hoặc render 3D nặng kéo dài, bạn nên tham khảo các dòng máy trạm hoặc laptop có trang bị card đồ họa rời nhé.");
                if (!string.IsNullOrWhiteSpace(specs))
                {
                    sb.AppendLine($"• Cấu hình thực tế: {specs}");
                }
                sb.Append("Bạn có thể bấm vào thẻ sản phẩm bên dưới để xem chi tiết nhé!");
                return sb.ToString();
            }

            // 4. Pin / Trọng lượng / Di chuyển
            if (q.Contains("pin") || q.Contains("nặng") || q.Contains("nhẹ") ||
                q.Contains("trọng lượng") || q.Contains("bao nhiêu kg") || q.Contains("mang đi"))
            {
                sb.AppendLine($"Dạ mẫu **{product.name}** thuộc phân khúc máy hiện đại, thiết kế mỏng nhẹ tiện lợi để bạn bỏ balo mang đi học hay đi làm hàng ngày.");
                if (!string.IsNullOrWhiteSpace(specs))
                {
                    sb.AppendLine($"• Thông số phần cứng: {specs}");
                }
                else
                {
                    sb.AppendLine("• Thông số chi tiết về khối lượng (kg) và dung lượng pin (Wh) được niêm yết đầy đủ tại trang chi tiết sản phẩm.");
                }
                sb.Append("Bạn có thể bấm vào nút 'Xem sản phẩm' bên dưới để xem thông số chính xác nhất nhé!");
                return sb.ToString();
            }

            // 5. Nâng cấp RAM / SSD
            if (q.Contains("nâng cấp") || q.Contains("thêm ram") || q.Contains("thêm ssd") || q.Contains("gắn thêm"))
            {
                sb.AppendLine($"Dạ khả năng nâng cấp RAM/SSD của **{product.name}** phụ thuộc vào phiên bản bo mạch cụ thể của nhà sản xuất.");
                if (!string.IsNullOrWhiteSpace(specs))
                {
                    sb.AppendLine($"• Cấu hình xuất xưởng: {specs}");
                }
                sb.Append("Để biết máy có sẵn khe cắm nâng cấp hay dùng RAM onboard, bạn vui lòng bấm 'Xem sản phẩm' hoặc liên hệ trực tiếp kỹ thuật EMUA để được hỗ trợ chính xác nhé!");
                return sb.ToString();
            }

            // 6. Câu hỏi đánh giá chung ("ổn không", "tốt không", "thế nào", "có nên mua")
            sb.AppendLine($"Dạ mẫu **{product.name}** (giá hiện tại: **{product.price}**) là sản phẩm chính hãng đang rất được ưa chuộng tại EMUA nhờ độ bền tốt, thiết kế hiện đại và chính sách bảo hành chính hãng uy tín.");
            if (!string.IsNullOrWhiteSpace(specs))
            {
                sb.AppendLine($"• Tóm tắt thông số: {specs}");
            }
            sb.Append("Bạn có thể bấm 'Xem sản phẩm' hoặc 'Mua ngay' bên dưới để nhận thêm các ưu đãi nhé!");
            return sb.ToString();
        }

        private static bool IsProfileRefinementQuery(string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            var q = message.Trim().ToLowerInvariant();
            if (RecommendationService.ExtractBudget(message) != null) return true;
            return q.Contains("tăng lên") || q.Contains("giảm xuống") || q.Contains("nếu") ||
                   q.Contains("đổi sang") || q.Contains("chuyển sang") || q.Contains("hãng ") ||
                   q.Contains("thương hiệu") || q.Contains("thì sao") || q.Contains("cần thêm");
        }

        public static ShoppingProfile MergeConversationalProfile(ShoppingProfile? previous, string message, EntityExtractor extractor)
        {
            var turn = extractor.ExtractProfile(message);
            if (previous == null) return turn;

            // Nếu user bắt đầu hỏi 1 danh mục mới hoàn toàn khác (vd trước hỏi Laptop, giờ hỏi Điện thoại) -> reset sang turn mới
            if (turn.ProductCategory != "All" && !string.Equals(turn.ProductCategory, previous.ProductCategory, StringComparison.OrdinalIgnoreCase))
                return turn;

            var merged = new ShoppingProfile
            {
                RawQuery = $"{previous.RawQuery} | {message}",
                ParserSource = turn.ParserSource,
                ProductCategory = turn.ProductCategory != "All" ? turn.ProductCategory : previous.ProductCategory,
                PrimaryPurpose = turn.PrimaryPurpose != "General" ? turn.PrimaryPurpose : previous.PrimaryPurpose,
                SecondaryPurpose = turn.SecondaryPurpose ?? previous.SecondaryPurpose,
                MinBudget = turn.OriginalMaxBudget.HasValue || turn.MinBudget.HasValue ? turn.MinBudget : previous.MinBudget,
                TargetBudget = turn.TargetBudget ?? previous.TargetBudget,
                OriginalMaxBudget = turn.OriginalMaxBudget ?? previous.OriginalMaxBudget,
                MaxBudget = turn.MaxBudget ?? previous.MaxBudget,
                FlexibleMaxBudget = turn.FlexibleMaxBudget ?? previous.FlexibleMaxBudget,
                PreferredBrands = turn.PreferredBrands.Count > 0 ? turn.PreferredBrands : new List<string>(previous.PreferredBrands),
                BrandConstraintMode = turn.PreferredBrands.Count > 0 ? turn.BrandConstraintMode : previous.BrandConstraintMode,
                PerformanceRequirement = turn.PerformanceRequirement != "Medium" ? turn.PerformanceRequirement : previous.PerformanceRequirement,
                BatteryRequirement = turn.BatteryRequirement != "Medium" ? turn.BatteryRequirement : previous.BatteryRequirement,
                WeightRequirement = turn.WeightRequirement != "Any" ? turn.WeightRequirement : previous.WeightRequirement,
                UpgradeabilityNeed = turn.UpgradeabilityNeed != "NiceToHave" ? turn.UpgradeabilityNeed : previous.UpgradeabilityNeed,
                ExpectedLifespanYears = turn.ExpectedLifespanYears ?? previous.ExpectedLifespanYears,
                MinRamGb = turn.MinRamGb ?? previous.MinRamGb,
                MinSsdGb = turn.MinSsdGb ?? previous.MinSsdGb,
                RequiresDedicatedGpu = turn.RequiresDedicatedGpu || previous.RequiresDedicatedGpu,
                RequiredGpuKeyword = turn.RequiredGpuKeyword ?? previous.RequiredGpuKeyword,
                RequiredCpuKeyword = turn.RequiredCpuKeyword ?? previous.RequiredCpuKeyword,
                MaxWeightKg = turn.MaxWeightKg ?? previous.MaxWeightKg,
                SoftwareNeeds = previous.SoftwareNeeds.Union(turn.SoftwareNeeds, StringComparer.OrdinalIgnoreCase).ToList(),
                GameNeeds = previous.GameNeeds.Union(turn.GameNeeds, StringComparer.OrdinalIgnoreCase).ToList()
            };

            EntityExtractor.BuildConstraintsAndPreferences((merged.RawQuery ?? "").ToLowerInvariant(), merged);
            EntityExtractor.AnalyzeProfileIntegrity(merged);
            return merged;
        }

        private static string BuildNoExactMatchChatAnswer(SmartAdvisorResponse res)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(res.ExecutiveSummary);
            if (res.Profile.ClarificationQuestions.Count > 0)
                sb.AppendLine("• " + res.Profile.ClarificationQuestions[0]);
            if (res.AlternativeMatches.Count > 0)
            {
                sb.AppendLine("Gợi ý tham khảo gần nhất (chưa đạt đủ điều kiện gốc):");
                foreach (var alt in res.AlternativeMatches.Take(2))
                {
                    sb.AppendLine($"• {alt.ProductName} ({alt.RecommendedVariant.Price:N0}đ) — {string.Join("; ", alt.UnmetRequirements.Take(2))}");
                }
            }
            sb.Append("Bạn có thể mở trang Smart Advisor để xem bảng chấm điểm và so sánh chi tiết nhé!");
            return sb.ToString();
        }
    }

    public class ChatConversationState
    {
        public int? LastProductId { get; set; }
        public List<ProductRecommendationDto> LastProducts { get; set; } = new();
        public BudgetInfo? LastBudget { get; set; }
        public decimal? LastLowestPrice { get; set; }
        public string? LastQuery { get; set; }
        public ConversationContext Context { get; set; } = new();
        public DateTimeOffset LastUpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    }

    public record ChatProductItemDto(
        int id,
        string name,
        string price,
        bool inStock,
        string? image,
        string url
    );

    public class ChatRequest
    {
        public string Message { get; set; } = string.Empty;
    }
}