(() => {
    "use strict";

    function digitsOnly(str) {
        return String(str || "").replace(/[^\d]/g, "");
    }

    function formatNumberVi(numStr) {
        const clean = digitsOnly(numStr);
        if (!clean) return "";
        return Number(clean).toLocaleString("vi-VN");
    }

    function formatVnd(amount) {
        const n = Number(amount) || 0;
        return `${n.toLocaleString("vi-VN")} ₫`;
    }

    function formatMillionHint(amount) {
        const n = Number(amount) || 0;
        if (n <= 0) return "";
        const m = n / 1_000_000;
        return m >= 1 ? `≈ ${Number.isInteger(m) ? m : m.toFixed(1)} triệu đồng` : `≈ ${n.toLocaleString("vi-VN")} ₫`;
    }

    function attachCurrencyInput(input) {
        if (!input || input.dataset.currencyBound === "1") return;
        input.dataset.currencyBound = "1";

        const rawName = input.getAttribute("name");
        let hidden = null;
        if (rawName) {
            hidden = document.createElement("input");
            hidden.type = "hidden";
            hidden.name = rawName;
            hidden.value = digitsOnly(input.value);
            input.removeAttribute("name");
            input.parentNode.insertBefore(hidden, input.nextSibling);
        }

        const hintId = input.getAttribute("data-currency-hint");
        const hintEl = hintId ? document.getElementById(hintId) : null;

        function sync() {
            const raw = digitsOnly(input.value);
            if (hidden) hidden.value = raw;
            input.dataset.rawValue = raw;
            if (hintEl) hintEl.textContent = formatMillionHint(raw);
        }

        if (input.value) {
            input.value = formatNumberVi(input.value);
        }
        sync();

        input.addEventListener("input", () => {
            const pos = input.selectionStart || 0;
            const beforeLen = input.value.length;
            const formatted = formatNumberVi(input.value);
            input.value = formatted;
            const diff = formatted.length - beforeLen;
            const nextPos = Math.max(0, pos + diff);
            try { input.setSelectionRange(nextPos, nextPos); } catch { }
            sync();
        });
    }

    function initAll(root = document) {
        root.querySelectorAll("input[data-currency-input]").forEach(attachCurrencyInput);
    }

    window.EmuaCurrency = {
        initAll,
        attachCurrencyInput,
        digitsOnly,
        formatNumberVi,
        formatVnd,
        formatMillionHint
    };

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", () => initAll());
    } else {
        initAll();
    }
})();
