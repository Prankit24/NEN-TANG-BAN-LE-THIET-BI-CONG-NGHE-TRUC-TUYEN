(function () {
    "use strict";

    const fmtVnd = (n) => new Intl.NumberFormat("vi-VN").format(Math.round(n || 0)) + "đ";
    const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (m) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" }[m]));

    const queryInput = document.getElementById("saQueryInput");
    const btnRunAdvisor = document.getElementById("btnRunAdvisor");
    const resultsArea = document.getElementById("saResultsArea");
    const alertBox = document.getElementById("saAlertBox");
    const profileGrid = document.getElementById("saProfileGrid");
    const clarificationBox = document.getElementById("saClarificationBox");
    const parserBadge = document.getElementById("saParserBadge");
    const configBox = document.getElementById("saRecommendedConfigBox");
    const execSummaryBox = document.getElementById("saExecutiveSummaryBox");
    const metaTiming = document.getElementById("saMetaTiming");
    const topProductsGrid = document.getElementById("saTopProductsGrid");
    const evaluatedCountText = document.getElementById("saEvaluatedCountText");
    const nearBudgetSection = document.getElementById("saNearBudgetSection");
    const nearBudgetGrid = document.getElementById("saNearBudgetGrid");

    const compareList = new Map(); // productId -> name
    let lastProfileRequest = null;

    function notify(type, msg) {
        if (window.EmuaNotify && typeof window.EmuaNotify[type] === "function") {
            window.EmuaNotify[type](msg);
        } else {
            alert(msg);
        }
    }

    function getAntiForgeryToken() {
        return document.querySelector('input[name="__RequestVerificationToken"]')?.value || "";
    }

    async function addVariantToCart(variantId, productName) {
        if (!variantId || variantId <= 0) {
            notify("warning", "Sản phẩm chưa có phiên bản hợp lệ.");
            return false;
        }
        if (!window.EMUA_IS_AUTHENTICATED && typeof window.addToGuestCart === "function") {
            window.addToGuestCart(variantId, 1);
            notify("success", `Đã thêm ${productName} vào giỏ hàng!`);
            return true;
        }
        try {
            const res = await fetch("/Cart/Add", {
                method: "POST",
                headers: {
                    "Content-Type": "application/json",
                    "RequestVerificationToken": getAntiForgeryToken(),
                    "Accept": "application/json"
                },
                body: JSON.stringify({ variantId: variantId, quantity: 1 })
            });
            const data = await res.json();
            if (res.ok && data) {
                if (typeof window.setGlobalCartCount === "function" && data.count !== undefined) {
                    window.setGlobalCartCount(data.count, true);
                }
                notify("success", `Đã thêm ${productName} vào giỏ hàng!`);
                return true;
            }
            notify("error", data?.message || "Không thể thêm vào giỏ hàng.");
            return false;
        } catch {
            notify("error", "Lỗi kết nối khi thêm vào giỏ hàng.");
            return false;
        }
    }

    // Quick samples
    document.querySelectorAll(".sa-chip[data-sample]").forEach((btn) => {
        btn.addEventListener("click", () => {
            if (queryInput) queryInput.value = btn.getAttribute("data-sample") || "";
            runAdvisor();
        });
    });

    document.getElementById("btnResetForm")?.addEventListener("click", () => {
        ["saCategory", "saPurpose", "saMinBudget", "saMaxBudget", "saBrand", "saPerf", "saBattery", "saWeight", "saUpgrade", "saYears"].forEach((id) => {
            const el = document.getElementById(id);
            if (el) el.value = "";
        });
    });

    function buildAnalyzePayload() {
        const minEl = document.getElementById("saMinBudget");
        const maxEl = document.getElementById("saMaxBudget");
        const minB = Number.parseFloat(minEl?.dataset?.rawValue || (minEl?.value || "").replace(/[^\d]/g, ""));
        const maxB = Number.parseFloat(maxEl?.dataset?.rawValue || (maxEl?.value || "").replace(/[^\d]/g, ""));
        const brand = document.getElementById("saBrand")?.value;
        const years = Number.parseInt(document.getElementById("saYears")?.value || "", 10);

        return {
            query: queryInput?.value || "",
            category: document.getElementById("saCategory")?.value || null,
            primaryPurpose: document.getElementById("saPurpose")?.value || null,
            minBudget: Number.isFinite(minB) && minB > 0 ? minB : null,
            maxBudget: Number.isFinite(maxB) && maxB > 0 ? maxB : null,
            preferredBrands: brand ? [brand] : null,
            performanceRequirement: document.getElementById("saPerf")?.value || null,
            batteryRequirement: document.getElementById("saBattery")?.value || null,
            weightRequirement: document.getElementById("saWeight")?.value || null,
            upgradeabilityNeed: document.getElementById("saUpgrade")?.value || null,
            expectedLifespanYears: Number.isFinite(years) && years > 0 ? years : null,
            useAiProvider: document.getElementById("saUseAiToggle")?.checked ?? true
        };
    }

    async function runAdvisor() {
        const payload = buildAnalyzePayload();
        lastProfileRequest = payload;

        if (!payload.query.trim() && !payload.category && !payload.primaryPurpose && !payload.maxBudget) {
            notify("warning", "Vui lòng nhập mô tả nhu cầu hoặc chọn ít nhất 1 tiêu chí.");
            return;
        }

        btnRunAdvisor.disabled = true;
        btnRunAdvisor.innerHTML = '<span class="spinner-border spinner-border-sm me-2"></span>Đang chấm điểm...';

        try {
            const res = await fetch("/SmartAdvisor/Analyze", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify(payload)
            });

            const data = await res.json();
            if (!res.ok || data.isBlockedBySecurity) {
                resultsArea.classList.remove("d-none");
                alertBox.innerHTML = `<div class="alert alert-danger"><i class="bi bi-shield-exclamation me-2"></i>${esc(data.securityWarning || "Yêu cầu không hợp lệ.")}</div>`;
                topProductsGrid.innerHTML = "";
                return;
            }

            renderAdvisorResponse(data);
        } catch {
            notify("error", "Không thể kết nối máy chủ phân tích.");
        } finally {
            btnRunAdvisor.disabled = false;
            btnRunAdvisor.innerHTML = '<i class="bi bi-cpu me-1"></i>Phân tích &amp; Chấm điểm';
        }
    }

    btnRunAdvisor?.addEventListener("click", runAdvisor);

    function renderAdvisorResponse(data) {
        resultsArea.classList.remove("d-none");
        const p = data.profile || {};
        parserBadge.textContent = "Parser: " + (p.parserSource || "RuleBased");

        // Alerts & Conflicts
        let alertsHtml = "";
        if (p.conflictsDetected && p.conflictsDetected.length > 0) {
            alertsHtml += `<div class="alert alert-warning mb-3">
                <div class="fw-bold mb-1"><i class="bi bi-exclamation-triangle-fill me-1"></i>Phát hiện mâu thuẫn trong nhu cầu:</div>
                <ul class="mb-0 ps-3 small">${p.conflictsDetected.map((c) => `<li>${esc(c)}</li>`).join("")}</ul>
            </div>`;
        }
        alertBox.innerHTML = alertsHtml;

        // Profile Grid
        const origBudget = p.originalMaxBudget || p.maxBudget;
        const budgetText = p.minBudget && origBudget && (!p.targetBudget || p.minBudget >= p.targetBudget * 0.85)
            ? `${fmtVnd(p.minBudget)} – ${fmtVnd(origBudget)}`
            : origBudget
                ? (p.targetBudget && p.flexibleMaxBudget && p.flexibleMaxBudget > origBudget
                    ? `Mục tiêu/Tối đa ${fmtVnd(origBudget)} (linh hoạt thay thế tới ${fmtVnd(p.flexibleMaxBudget)})`
                    : `Tối đa ${fmtVnd(origBudget)}`)
                : p.minBudget ? `Từ ${fmtVnd(p.minBudget)}` : "Chưa giới hạn";

        const brandDisplay = (p.preferredBrands && p.preferredBrands.length)
            ? `${p.preferredBrands.join(" / ")} (${p.brandConstraintMode === "Mandatory" ? "Bắt buộc" : "Ưu tiên"})`
            : "Mọi hãng";

        const items = [
            ["Danh mục", p.productCategory || "All"],
            ["Mục đích chính", p.primaryPurpose || "General"],
            ["Ngân sách gốc", budgetText],
            ["Thương hiệu", brandDisplay],
            ["Điều kiện bắt buộc", (p.mustHaveConstraints && p.mustHaveConstraints.length) ? p.mustHaveConstraints.join("; ") : "Theo danh mục & ngân sách"],
            ["Ưu tiên mềm", (p.flexiblePreferences && p.flexiblePreferences.length) ? p.flexiblePreferences.join("; ") : "Cân đối tổng thể"]
        ];
        profileGrid.innerHTML = items.map(([k, v]) =>
            `<div class="sa-profile-item"><small>${esc(k)}</small><strong>${esc(v)}</strong></div>`
        ).join("");

        if (p.clarificationQuestions && p.clarificationQuestions.length > 0) {
            clarificationBox.innerHTML = `<div class="alert alert-info py-2 px-3 small mb-0">
                <strong><i class="bi bi-question-circle me-1"></i>Gợi ý làm rõ thêm để chọn chuẩn hơn:</strong>
                <ul class="mb-0 ps-3 mt-1">${p.clarificationQuestions.map((q) => `<li>${esc(q)}</li>`).join("")}</ul>
            </div>`;
        } else {
            clarificationBox.innerHTML = "";
        }

        // Recommended Config
        const cfg = data.recommendedConfig || {};
        configBox.innerHTML = `
            <div class="fw-bold text-primary mb-2">${esc(cfg.summaryTitle || "")}</div>
            <ul class="list-unstyled mb-0">
                <li><strong>CPU:</strong> ${esc(cfg.cpuTarget)}</li>
                <li><strong>RAM:</strong> ${esc(cfg.ramTarget)}</li>
                <li><strong>Lưu trữ:</strong> ${esc(cfg.storageTarget)}</li>
                <li><strong>GPU:</strong> ${esc(cfg.gpuTarget)}</li>
                <li><strong>Màn hình &amp; Pin:</strong> ${esc(cfg.displayBatteryTarget)}</li>
            </ul>`;

        execSummaryBox.innerHTML = esc(data.executiveSummary || "").replace(/\*\*(.*?)\*\*/g, "<strong>$1</strong>");
        metaTiming.textContent = `Nguồn tóm tắt: ${data.aiNarrationProvider} • Thời gian xử lý: ${data.elapsedMs} ms`;
        evaluatedCountText.textContent = `Đã sàng lọc & chấm điểm ${data.candidateEvaluatedCount} ứng viên hợp lệ`;

        const exactList = data.exactMatches || data.topProducts || [];
        const altList = data.alternativeMatches || data.nearBudgetAlternatives || [];

        // ExactMatches
        if (exactList.length > 0) {
            topProductsGrid.innerHTML = exactList.map((prod, idx) => renderProductCard(prod, idx, false)).join("");
        } else {
            topProductsGrid.innerHTML = `<div class="col-12">
                <div class="emua-empty-state border">
                    <div class="emua-empty-icon"><i class="bi bi-shield-x"></i></div>
                    <h4 class="emua-empty-title">NoExactMatch — Không có sản phẩm đạt 100% điều kiện bắt buộc</h4>
                    <p class="emua-empty-desc">${esc(data.executiveSummary)}</p>
                </div>
            </div>`;
        }

        if (altList.length > 0) {
            nearBudgetSection.classList.remove("d-none");
            nearBudgetGrid.innerHTML = altList.map((prod, idx) => renderProductCard(prod, idx, true)).join("");
        } else {
            nearBudgetSection.classList.add("d-none");
            nearBudgetGrid.innerHTML = "";
        }

        bindProductCardActions();
    }

    function renderProductCard(prod, idx, isNearFallback) {
        const rv = prod.recommendedVariant || {};
        const specs = prod.specs || {};
        const sc = prod.score || { totalScore: 0, criteria: [] };
        const collapseId = `scoreDetail_${isNearFallback ? "near_" : ""}${prod.productId}_${idx}`;
        const isChecked = compareList.has(prod.productId);

        const tags = [
            specs.cpuModel ? `CPU: ${specs.cpuModel}` : null,
            specs.ramGb ? `RAM: ${specs.ramGb}GB` : null,
            specs.ssdGb ? `SSD: ${specs.ssdGb >= 1024 ? (specs.ssdGb / 1024) + "TB" : specs.ssdGb + "GB"}` : null,
            specs.gpuModel ? `GPU: ${specs.gpuModel}` : null,
            specs.batteryText ? specs.batteryText : null
        ].filter(Boolean);

        const criteriaHtml = (sc.criteria || []).map((c) => `
            <div class="mb-2">
                <div class="d-flex justify-content-between small">
                    <span>${esc(c.label)} (${Math.round(c.weight * 100)}%)</span>
                    <strong>${c.rawScore.toFixed(0)}/100</strong>
                </div>
                <div class="sa-breakdown-bar"><div class="sa-breakdown-fill" style="width:${Math.min(100, c.rawScore)}%"></div></div>
                <div class="text-muted" style="font-size:11px;">${esc(c.explanation)}</div>
            </div>
        `).join("");

        return `
        <div class="col-lg-4 col-md-6">
            <div class="sa-product-card ${!isNearFallback && prod.rank === 1 ? "is-rank-1" : ""}">
                <div class="d-flex justify-content-between align-items-center">
                    <span class="sa-rank-badge">
                        ${isNearFallback ? '<i class="bi bi-exclamation-circle"></i> Phương án thay thế' : `<i class="bi bi-award-fill"></i> Đạt chuẩn #${prod.rank}`}
                    </span>
                    <span class="sa-score-pill" title="${esc(prod.scoreExplanationNote || "Điểm phù hợp tiêu chí tất định")}">Điểm tiêu chí: ${sc.totalScore.toFixed(1)}/100</span>
                </div>

                <img src="${esc(prod.imageUrl || "/images/no-image.webp")}" alt="${esc(prod.productName)}"
                     class="sa-prod-thumb" onerror="this.onerror=null;this.src='/images/no-image.webp';" />

                <div class="d-flex justify-content-between align-items-center small text-muted">
                    <span>${esc(prod.brandName)} • ${esc(prod.categoryName)}</span>
                    <span class="badge bg-light text-dark border" title="Độ đầy đủ thông số kỹ thuật trong kho">Dữ liệu ${Math.round(prod.dataCompletenessPercent || 0)}%</span>
                </div>
                <h5 class="fw-bold fs-6 mb-1 mt-1">${esc(prod.productName)}</h5>
                <div class="small text-secondary mb-2">Phiên bản: <strong>${esc(rv.label)}</strong> (Còn ${rv.Stock ?? rv.stock} sp)</div>

                <div class="d-flex align-items-baseline justify-content-between mb-2">
                    <div>
                        <span class="fs-5 fw-bold text-danger">${fmtVnd(rv.price)}</span>
                        ${prod.budgetExcessAmount > 0 ? `<div class="small text-danger fw-semibold"><i class="bi bi-arrow-up-right"></i> Vượt ngân sách gốc +${fmtVnd(prod.budgetExcessAmount)}</div>` : ""}
                    </div>
                    <span class="small text-warning fw-semibold">
                        ${prod.reviewCount > 0 ? `★ ${prod.averageRating.toFixed(1)} (${prod.reviewCount} đg)` : "Chưa có đánh giá"}
                    </span>
                </div>

                <div class="sa-spec-tags">
                    ${tags.map((t) => `<span class="sa-spec-tag">${esc(t)}</span>`).join("")}
                </div>

                ${(prod.metRequirements || []).length ? `<div class="small mb-1"><strong class="text-success">✓ Đã đáp ứng:</strong> ${esc(prod.metRequirements.slice(0, 3).join("; "))}</div>` : ""}
                ${(prod.unmetRequirements || []).length ? `<div class="alert alert-danger py-1 px-2 small mb-1"><strong>✗ Chưa đáp ứng:</strong> ${esc(prod.unmetRequirements.join("; "))}</div>` : ""}
                ${(prod.unverifiedSpecs || []).length ? `<div class="small text-warning-emphasis mb-1"><strong>? Chưa xác minh:</strong> ${esc(prod.unverifiedSpecs.slice(0, 2).join("; "))}</div>` : ""}
                ${(prod.strengths || []).length ? `<div class="small mb-1"><strong class="text-primary">★ Điểm mạnh:</strong> ${esc(prod.strengths.slice(0, 2).join("; "))}</div>` : ""}
                ${(prod.considerations || []).length ? `<div class="small text-secondary mb-2"><strong>• Cần cân nhắc:</strong> ${esc(prod.considerations[0])}</div>` : ""}

                <button class="btn btn-sm btn-outline-secondary w-100 mb-2" type="button" data-bs-toggle="collapse" data-bs-target="#${collapseId}">
                    <i class="bi bi-bar-chart-line me-1"></i>Xem chi tiết chấm điểm
                </button>
                <div class="collapse mb-2 p-2 bg-light rounded border" id="${collapseId}">
                    ${criteriaHtml}
                </div>

                <div class="mt-auto pt-2 border-top d-flex flex-column gap-2">
                    <div class="d-flex gap-2">
                        <a href="${esc(prod.detailUrl)}" class="btn btn-sm btn-outline-primary flex-grow-1">Xem chi tiết</a>
                        <button type="button" class="btn btn-sm btn-primary flex-grow-1 btn-sa-add-cart"
                                data-variant-id="${rv.variantId}" data-product-name="${esc(prod.productName)}">
                            <i class="bi bi-bag-plus me-1"></i>Thêm giỏ hàng
                        </button>
                    </div>
                    <div class="d-flex justify-content-between align-items-center">
                        <label class="small d-flex align-items-center gap-1 cursor-pointer mb-0">
                            <input type="checkbox" class="form-check-input mt-0 sa-compare-cb"
                                   data-id="${prod.productId}" data-name="${esc(prod.productName)}" ${isChecked ? "checked" : ""} />
                            <span>So sánh</span>
                        </label>
                        <button type="button" class="btn btn-link btn-sm p-0 text-decoration-none btn-sa-review-intel" data-id="${prod.productId}">
                            <i class="bi bi-chat-quote me-1"></i>Phân tích đánh giá
                        </button>
                    </div>
                </div>
            </div>
        </div>`;
    }

    function bindProductCardActions() {
        document.querySelectorAll(".btn-sa-add-cart").forEach((btn) => {
            btn.addEventListener("click", () => {
                const vid = Number.parseInt(btn.getAttribute("data-variant-id"), 10);
                const pname = btn.getAttribute("data-product-name") || "Sản phẩm";
                addVariantToCart(vid, pname);
            });
        });

        document.querySelectorAll(".sa-compare-cb").forEach((cb) => {
            cb.addEventListener("change", () => {
                const id = Number.parseInt(cb.getAttribute("data-id"), 10);
                const name = cb.getAttribute("data-name") || `SP #${id}`;
                if (cb.checked) {
                    if (compareList.size >= 3) {
                        cb.checked = false;
                        notify("warning", "Chỉ có thể so sánh tối đa 3 sản phẩm cùng lúc.");
                        return;
                    }
                    compareList.set(id, name);
                } else {
                    compareList.delete(id);
                }
                syncCompareTray();
            });
        });

        document.querySelectorAll(".btn-sa-review-intel").forEach((btn) => {
            btn.addEventListener("click", () => openReviewInsights(Number.parseInt(btn.getAttribute("data-id"), 10)));
        });
    }

    function syncCompareTray() {
        const count = compareList.size;
        const badge = document.getElementById("compareCountBadge");
        const tray = document.getElementById("saCompareTray");
        const trayCount = document.getElementById("saTrayCount");
        const trayNames = document.getElementById("saTrayNames");
        const chipsBox = document.getElementById("saSelectedCompareChips");

        if (badge) badge.textContent = String(count);
        if (trayCount) trayCount.textContent = String(count);
        if (trayNames) trayNames.textContent = Array.from(compareList.values()).join(" vs ");
        if (tray) tray.classList.toggle("d-none", count === 0);

        if (chipsBox) {
            chipsBox.innerHTML = Array.from(compareList.entries()).map(([id, name]) =>
                `<span class="badge bg-primary d-inline-flex align-items-center gap-2 py-2 px-3">
                    <span>${esc(name)}</span>
                    <button type="button" class="btn-close btn-close-white btn-sm remove-compare-chip" data-id="${id}" aria-label="Bỏ"></button>
                </span>`
            ).join("");

            chipsBox.querySelectorAll(".remove-compare-chip").forEach((b) => {
                b.addEventListener("click", () => {
                    const id = Number.parseInt(b.getAttribute("data-id"), 10);
                    compareList.delete(id);
                    document.querySelectorAll(`.sa-compare-cb[data-id="${id}"]`).forEach((c) => { c.checked = false; });
                    syncCompareTray();
                });
            });
        }
    }

    document.getElementById("btnTrayCompareNow")?.addEventListener("click", () => {
        const tabBtn = document.getElementById("tab-compare-btn");
        if (tabBtn) bootstrap.Tab.getOrCreateInstance(tabBtn).show();
        runComparison();
    });

    document.getElementById("btnRunCompare")?.addEventListener("click", runComparison);
    document.getElementById("btnClearCompare")?.addEventListener("click", () => {
        compareList.clear();
        document.querySelectorAll(".sa-compare-cb").forEach((c) => { c.checked = false; });
        document.getElementById("saComparisonOutput").innerHTML = "";
        syncCompareTray();
    });

    document.getElementById("btnCompareSearch")?.addEventListener("click", async () => {
        const q = document.getElementById("saCompareSearchInput")?.value || "";
        const res = await fetch("/SmartAdvisor/SearchProducts?q=" + encodeURIComponent(q));
        const items = await res.json();
        const box = document.getElementById("saCompareSearchResults");
        box.innerHTML = items.map((x) =>
            `<button type="button" class="sa-chip add-search-compare" data-id="${x.productId}" data-name="${esc(x.name)}">
                + ${esc(x.name)} (${fmtVnd(x.minPrice)})
            </button>`
        ).join("") || '<span class="small text-muted">Không tìm thấy sản phẩm nào.</span>';

        box.querySelectorAll(".add-search-compare").forEach((btn) => {
            btn.addEventListener("click", () => {
                const id = Number.parseInt(btn.getAttribute("data-id"), 10);
                const name = btn.getAttribute("data-name");
                if (compareList.size >= 3 && !compareList.has(id)) {
                    notify("warning", "Tối đa 3 sản phẩm so sánh.");
                    return;
                }
                compareList.set(id, name);
                syncCompareTray();
            });
        });
    });

    async function runComparison() {
        const output = document.getElementById("saComparisonOutput");
        if (compareList.size < 2) {
            notify("warning", "Vui lòng chọn ít nhất 2 sản phẩm để so sánh.");
            return;
        }
        output.innerHTML = '<div class="text-center py-4"><div class="spinner-border text-primary"></div></div>';

        try {
            const res = await fetch("/SmartAdvisor/Compare", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({
                    productIds: Array.from(compareList.keys()),
                    profileContext: lastProfileRequest
                })
            });
            const data = await res.json();
            if (!data.success) {
                output.innerHTML = `<div class="alert alert-warning">${esc(data.message)}</div>`;
                return;
            }

            const ps = data.products || [];
            const rows = [
                ["Giá bán (bản gợi ý)", (p) => `<strong class="text-danger">${fmtVnd(p.recommendedVariant?.price)}</strong> <div class="small text-muted">${esc(p.recommendedVariant?.label)}</div>`],
                ["Điểm phù hợp", (p) => `<span class="badge bg-success fs-6">${p.score.totalScore.toFixed(1)}/100</span>`],
                ["Tồn kho", (p) => `${p.totalStock} sản phẩm`],
                ["Đánh giá", (p) => p.reviewCount > 0 ? `★ ${p.averageRating.toFixed(1)}/5 (${p.reviewCount} lượt)` : '<span class="text-muted">Chưa có</span>'],
                ["CPU", (p) => esc(p.specs?.cpuModel || "Chưa cập nhật")],
                ["GPU", (p) => esc(p.specs?.gpuModel || "Chưa cập nhật")],
                ["RAM", (p) => p.specs?.ramGb ? `${p.specs.ramGb} GB` : "Chưa cập nhật"],
                ["SSD / Lưu trữ", (p) => p.specs?.ssdGb ? `${p.specs.ssdGb >= 1024 ? (p.specs.ssdGb / 1024) + " TB" : p.specs.ssdGb + " GB"}` : "Chưa cập nhật"],
                ["Màn hình", (p) => esc(p.specs?.screenInfo || "Chưa cập nhật")],
                ["Pin", (p) => esc(p.specs?.batteryText || "Chưa cập nhật")],
                ["Trọng lượng", (p) => esc(p.specs?.weightText || "Chưa cập nhật")],
                ["Khả năng nâng cấp", (p) => esc(p.specs?.upgradeabilityText || "Chưa có dữ liệu")]
            ];

            output.innerHTML = `
                <div class="alert alert-primary small mb-3">
                    <strong><i class="bi bi-lightbulb-fill me-1"></i>Nhận định giá trị:</strong> ${esc(data.cheapestVsBestExplanation)}
                </div>
                <div class="table-responsive mb-3">
                    <table class="table table-bordered sa-compare-table mb-0">
                        <thead>
                            <tr>
                                <th>Tiêu chí</th>
                                ${ps.map((p) => `<th class="text-center"><a href="${esc(p.detailUrl)}" class="text-decoration-none">${esc(p.productName)}</a></th>`).join("")}
                            </tr>
                        </thead>
                        <tbody>
                            ${rows.map(([lbl, fn]) => `<tr><th>${esc(lbl)}</th>${ps.map((p) => `<td>${fn(p)}</td>`).join("")}</tr>`).join("")}
                        </tbody>
                    </table>
                </div>
                <div class="row g-3">
                    <div class="col-md-6">
                        <div class="border rounded p-3 bg-light h-100">
                            <h6 class="fw-bold mb-2"><i class="bi bi-check2-circle text-primary me-1"></i>Khác biệt quan trọng</h6>
                            <ul class="small mb-0 ps-3">
                                ${(data.keyDifferences || []).map((d) => `<li><strong>${esc(d.attribute)}:</strong> ${esc(d.summary)}</li>`).join("")}
                            </ul>
                        </div>
                    </div>
                    <div class="col-md-6">
                        <div class="border rounded p-3 bg-light h-100">
                            <h6 class="fw-bold mb-2"><i class="bi bi-bullseye text-success me-1"></i>Sản phẩm nào hợp cho từng mục đích?</h6>
                            <ul class="small mb-0 ps-3">
                                ${(data.purposeVerdicts || []).map((v) => `<li><strong>${esc(v.purposeLabel)}:</strong> ${esc(v.recommendedProductName)} — ${esc(v.reason)}</li>`).join("")}
                            </ul>
                        </div>
                    </div>
                </div>`;
        } catch {
            output.innerHTML = '<div class="alert alert-danger">Lỗi khi thực hiện so sánh sản phẩm.</div>';
        }
    }

    async function openReviewInsights(productId) {
        const body = document.getElementById("saReviewIntelBody");
        body.innerHTML = '<div class="text-center py-3"><div class="spinner-border spinner-border-sm text-primary"></div></div>';
        const modal = bootstrap.Modal.getOrCreateInstance(document.getElementById("saReviewIntelModal"));
        modal.show();

        try {
            const res = await fetch(`/SmartAdvisor/ReviewInsights?productId=${productId}`);
            const d = await res.json();
            if (!d.hasSufficientData) {
                body.innerHTML = `<div class="alert alert-info mb-0">${esc(d.statusMessage)}</div>`;
                return;
            }
            body.innerHTML = `
                <p class="small text-muted mb-2">${esc(d.statusMessage)}</p>
                ${(d.topStrengths || []).length ? `<div class="mb-2"><strong class="text-success small">Điểm mạnh được khen:</strong><ul class="small mb-0 ps-3">${d.topStrengths.map((s) => `<li>${esc(s)}</li>`).join("")}</ul></div>` : ""}
                ${(d.topWeaknesses || []).length ? `<div class="mb-2"><strong class="text-danger small">Điểm khách góp ý:</strong><ul class="small mb-0 ps-3">${d.topWeaknesses.map((w) => `<li>${esc(w)}</li>`).join("")}</ul></div>` : ""}
                <div class="mt-3"><strong class="small d-block mb-1">Khía cạnh được đề cập:</strong>
                    <div class="d-flex flex-wrap gap-2">${(d.aspects || []).map((a) => `<span class="badge bg-light text-dark border">${esc(a.aspect)} (${a.mentionCount})</span>`).join("")}</div>
                </div>`;
        } catch {
            body.innerHTML = '<div class="alert alert-danger mb-0">Không thể tải phân tích đánh giá.</div>';
        }
    }

    // Smart Bundle
    document.getElementById("btnOptimizeBundle")?.addEventListener("click", async () => {
        const out = document.getElementById("saBundleOutput");
        const budgetEl = document.getElementById("saBundleBudget");
        const budget = Number.parseFloat(budgetEl?.dataset?.rawValue || (budgetEl?.value || "0").replace(/[^\d]/g, ""));
        out.innerHTML = '<div class="text-center py-3"><div class="spinner-border text-primary"></div></div>';

        try {
            const res = await fetch("/SmartAdvisor/OptimizeBundle", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({
                    maxTotalBudget: budget,
                    primaryPurpose: document.getElementById("saBundlePurpose")?.value || "ITStudent",
                    includeLaptop: document.getElementById("bndLaptop")?.checked ?? true,
                    includeMouse: document.getElementById("bndMouse")?.checked ?? true,
                    includeKeyboard: document.getElementById("bndKeyboard")?.checked ?? true,
                    includeAudio: document.getElementById("bndAudio")?.checked ?? true,
                    includeAccessory: document.getElementById("bndAccessory")?.checked ?? true,
                    includeMonitor: document.getElementById("bndMonitor")?.checked ?? false
                })
            });
            const d = await res.json();
            if (!d.success) {
                out.innerHTML = `<div class="alert alert-warning">${esc(d.message)}</div>`;
                return;
            }

            out.innerHTML = `
                <div class="d-flex flex-wrap justify-content-between align-items-center bg-light border rounded p-3 mb-3">
                    <div>
                        <div class="small text-muted">Tổng chi phí bộ ${d.items.length} thiết bị</div>
                        <div class="fs-5 fw-bold text-danger">${fmtVnd(d.totalPrice)} <span class="small text-success fw-normal">(Còn dư ${fmtVnd(d.remainingBudget)})</span></div>
                    </div>
                    <button type="button" class="btn btn-success btn-sm fw-semibold" id="btnConfirmAddBundle">
                        <i class="bi bi-cart-check me-1"></i>Xác nhận thêm cả bộ vào giỏ hàng
                    </button>
                </div>
                <div class="table-responsive mb-2">
                    <table class="table table-sm table-bordered align-middle mb-0">
                        <thead class="table-light">
                            <tr><th>Vị trí</th><th>Sản phẩm</th><th>Phiên bản</th><th>Giá</th><th>Kho</th><th>Tương thích</th></tr>
                        </thead>
                        <tbody>
                            ${d.items.map((it) => `<tr>
                                <td><strong>${esc(it.slotName)}</strong></td>
                                <td><a href="${esc(it.detailUrl)}">${esc(it.productName)}</a></td>
                                <td class="small">${esc(it.variantLabel)}</td>
                                <td class="fw-bold text-danger">${fmtVnd(it.price)}</td>
                                <td>${it.stock}</td>
                                <td class="small ${it.compatibilityVerified ? "text-success" : "text-warning-emphasis"}">${esc(it.compatibilityNote)}</td>
                            </tr>`).join("")}
                        </tbody>
                    </table>
                </div>
                ${(d.missingSlots || []).length ? `<div class="small text-muted">Các nhóm chưa ghép được trong phần ngân sách còn lại: ${esc(d.missingSlots.join(", "))}</div>` : ""}`;

            document.getElementById("btnConfirmAddBundle")?.addEventListener("click", async function () {
                this.disabled = true;
                let okCount = 0;
                for (const it of d.items) {
                    if (await addVariantToCart(it.variantId, it.productName)) okCount++;
                }
                this.disabled = false;
                if (okCount === d.items.length) {
                    notify("success", `Đã thêm trọn bộ ${okCount} sản phẩm vào giỏ hàng!`);
                }
            });
        } catch {
            out.innerHTML = '<div class="alert alert-danger">Lỗi khi tối ưu bộ thiết bị.</div>';
        }
    });
})();
