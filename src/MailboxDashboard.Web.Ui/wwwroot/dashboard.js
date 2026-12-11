window.mailboxDashboard = {
    applyTheme: function (themeId) {
        document.documentElement.dataset.theme = themeId || "dark";
        try { localStorage.setItem("mailboxAspireTheme", themeId || "dark"); } catch {}
    },
    getSavedTheme: function () {
        try { return localStorage.getItem("mailboxAspireTheme") || "dark"; } catch { return "dark"; }
    },
    applyDensity: function (density) {
        document.documentElement.dataset.density = density || "comfortable";
        try { localStorage.setItem("mailboxAspireDensity", density || "comfortable"); } catch {}
    },
    getSavedDensity: function () {
        try { return localStorage.getItem("mailboxAspireDensity") || "comfortable"; } catch { return "comfortable"; }
    },
    downloadTextFile: function (fileName, contentType, content) {
        const blob = new Blob([content], { type: contentType || "text/plain;charset=utf-8" });
        const url = URL.createObjectURL(blob);
        const a = document.createElement("a");
        a.href = url;
        a.download = fileName;
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    },
    copyText: async function (text) {
        if (navigator.clipboard && navigator.clipboard.writeText) {
            await navigator.clipboard.writeText(text);
            return true;
        }
        return false;
    },

    /* ── Interactive Mind Map Pan / Zoom / Export ───────────────────────── */
    _mindMaps: {},

    initMindMap: function (viewportId) {
        const viewport = document.getElementById(viewportId);
        if (!viewport) return;
        if (this._mindMaps[viewportId] && this._mindMaps[viewportId].el === viewport) {
            this._applyTransform(viewportId);
            return;
        }

        const state = { el: viewport, x: 0, y: 0, scale: 1, dragging: false, startX: 0, startY: 0, moved: false };
        this._mindMaps[viewportId] = state;

        viewport.addEventListener("wheel", (e) => {
            e.preventDefault();
            const rect = viewport.getBoundingClientRect();
            const mx = e.clientX - rect.left;
            const my = e.clientY - rect.top;
            const factor = e.deltaY < 0 ? 1.12 : 0.89;
            const nextScale = Math.min(2.6, Math.max(0.35, state.scale * factor));
            const ratio = nextScale / state.scale;
            state.x = mx - (mx - state.x) * ratio;
            state.y = my - (my - state.y) * ratio;
            state.scale = nextScale;
            this._applyTransform(viewportId);
        }, { passive: false });

        viewport.addEventListener("pointerdown", (e) => {
            if (e.button !== 0) return;
            if (e.target.closest(".mm-node, .mm-expand-btn, button, a")) return;
            state.dragging = true;
            state.moved = false;
            state.startX = e.clientX - state.x;
            state.startY = e.clientY - state.y;
            viewport.classList.add("is-dragging");
            viewport.setPointerCapture(e.pointerId);
        });

        viewport.addEventListener("pointermove", (e) => {
            if (!state.dragging) return;
            state.x = e.clientX - state.startX;
            state.y = e.clientY - state.startY;
            state.moved = true;
            this._applyTransform(viewportId);
        });

        const endDrag = (e) => {
            if (!state.dragging) return;
            state.dragging = false;
            viewport.classList.remove("is-dragging");
            try { viewport.releasePointerCapture(e.pointerId); } catch {}
        };
        viewport.addEventListener("pointerup", endDrag);
        viewport.addEventListener("pointercancel", endDrag);
        this._applyTransform(viewportId);
    },

    _applyTransform: function (viewportId) {
        const state = this._mindMaps[viewportId];
        if (!state) return;
        const stage = state.el.querySelector(".mindmap-stage");
        if (stage) {
            stage.style.transform = `translate(${state.x.toFixed(1)}px, ${state.y.toFixed(1)}px) scale(${state.scale.toFixed(3)})`;
        }
        const readout = document.getElementById(viewportId + "-zoom");
        if (readout) {
            readout.textContent = `${Math.round(state.scale * 100)}%`;
        }
    },

    zoomMindMap: function (viewportId, deltaFactor) {
        const state = this._mindMaps[viewportId];
        if (!state) return;
        const rect = state.el.getBoundingClientRect();
        const cx = rect.width / 2;
        const cy = rect.height / 2;
        const nextScale = Math.min(2.6, Math.max(0.35, state.scale * deltaFactor));
        const ratio = nextScale / state.scale;
        state.x = cx - (cx - state.x) * ratio;
        state.y = cy - (cy - state.y) * ratio;
        state.scale = nextScale;
        this._applyTransform(viewportId);
    },

    resetMindMap: function (viewportId) {
        const state = this._mindMaps[viewportId];
        if (!state) return;
        state.x = 0;
        state.y = 0;
        state.scale = 1;
        this._applyTransform(viewportId);
    },

    _serializeResolvedSvg: function (svgId) {
        const svg = document.getElementById(svgId);
        if (!svg) return null;
        const clone = svg.cloneNode(true);
        const cs = getComputedStyle(document.documentElement);
        const resolveVar = (val) => {
            if (!val || typeof val !== "string" || !val.includes("var(")) return val;
            return val.replace(/var\((--[a-zA-Z0-9-]+)\)/g, (_, name) => cs.getPropertyValue(name).trim() || "#888888");
        };

        const bg = cs.getPropertyValue("--surface-2").trim() || "#0f1628";
        clone.setAttribute("xmlns", "http://www.w3.org/2000/svg");
        clone.style.background = bg;

        const all = [clone, ...clone.querySelectorAll("*")];
        for (const el of all) {
            for (const attr of ["fill", "stroke", "color", "stop-color"]) {
                const v = el.getAttribute(attr);
                if (v && v.includes("var(")) el.setAttribute(attr, resolveVar(v));
            }
            if (el.tagName === "text") {
                el.setAttribute("font-family", "Segoe UI, Inter, system-ui, sans-serif");
            }
        }
        return new XMLSerializer().serializeToString(clone);
    },

    exportMindMapSvg: function (svgId, fileName) {
        const markup = this._serializeResolvedSvg(svgId);
        if (!markup) return;
        this.downloadTextFile(fileName || "mailbox-permission-mindmap.svg", "image/svg+xml;charset=utf-8", markup);
    },

    exportMindMapPng: function (svgId, fileName) {
        const svg = document.getElementById(svgId);
        const markup = this._serializeResolvedSvg(svgId);
        if (!svg || !markup) return;

        const vb = svg.viewBox.baseVal;
        const w = (vb && vb.width) ? vb.width : svg.clientWidth || 1200;
        const h = (vb && vb.height) ? vb.height : svg.clientHeight || 600;
        const scale = 2;

        const img = new Image();
        const blob = new Blob([markup], { type: "image/svg+xml;charset=utf-8" });
        const url = URL.createObjectURL(blob);
        img.onload = () => {
            const canvas = document.createElement("canvas");
            canvas.width = Math.round(w * scale);
            canvas.height = Math.round(h * scale);
            const ctx = canvas.getContext("2d");
            const bg = getComputedStyle(document.documentElement).getPropertyValue("--surface-2").trim() || "#0f1628";
            ctx.fillStyle = bg;
            ctx.fillRect(0, 0, canvas.width, canvas.height);
            ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
            URL.revokeObjectURL(url);
            canvas.toBlob((pngBlob) => {
                if (!pngBlob) return;
                const dlUrl = URL.createObjectURL(pngBlob);
                const a = document.createElement("a");
                a.href = dlUrl;
                a.download = fileName || "mailbox-permission-mindmap.png";
                document.body.appendChild(a);
                a.click();
                a.remove();
                setTimeout(() => URL.revokeObjectURL(dlUrl), 1000);
            }, "image/png");
        };
        img.src = url;
    }
};
