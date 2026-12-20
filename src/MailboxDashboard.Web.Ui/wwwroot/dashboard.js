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

    /* ── Interactive Mind Map Pan / Zoom / Draggable Nodes / Export ─────── */
    _mindMaps: {},

    _layoutStorageKey: function (layoutKey) {
        return "mailboxAspireMindMapLayout::" + (layoutKey || "default");
    },

    _loadNodeOffsets: function (layoutKey) {
        try {
            const raw = localStorage.getItem(this._layoutStorageKey(layoutKey));
            if (!raw) return {};
            const parsed = JSON.parse(raw);
            return parsed && typeof parsed === "object" ? parsed : {};
        } catch {
            return {};
        }
    },

    _saveNodeOffsets: function (layoutKey, offsets) {
        try {
            localStorage.setItem(this._layoutStorageKey(layoutKey), JSON.stringify(offsets || {}));
        } catch {}
    },

    _getNodeBox: function (svg, nodeId, offsets) {
        const el = svg.querySelector(`.mm-draggable[data-node-id="${CSS.escape(nodeId)}"]`);
        if (!el) return null;
        const bx = parseFloat(el.getAttribute("data-base-x") || "0");
        const by = parseFloat(el.getAttribute("data-base-y") || "0");
        const w = parseFloat(el.getAttribute("data-node-w") || "0");
        const h = parseFloat(el.getAttribute("data-node-h") || "0");
        const off = offsets[nodeId] || { dx: 0, dy: 0 };
        const x = bx + (off.dx || 0);
        const y = by + (off.dy || 0);
        return { x, y, w, h, cx: x + w / 2, cy: y + h / 2 };
    },

    _rerouteEdges: function (svg, offsets) {
        if (!svg) return;
        const edges = svg.querySelectorAll("path[data-from-node][data-to-node]");
        for (const edge of edges) {
            const fromId = edge.getAttribute("data-from-node");
            const toId = edge.getAttribute("data-to-node");
            const fromBox = this._getNodeBox(svg, fromId, offsets);
            const toBox = this._getNodeBox(svg, toId, offsets);
            if (!fromBox || !toBox) continue;

            const toIsRight = toBox.cx >= fromBox.cx;
            const sx = toIsRight ? (fromBox.x + fromBox.w) : fromBox.x;
            const sy = fromBox.cy;
            const ex = toIsRight ? toBox.x : (toBox.x + toBox.w);
            const ey = toBox.cy;

            const dx = Math.abs(ex - sx);
            const curve = Math.max(42, dx * 0.48);
            const c1x = toIsRight ? (sx + curve) : (sx - curve);
            const c2x = toIsRight ? (ex - curve) : (ex + curve);

            edge.setAttribute("d", `M ${sx.toFixed(1)} ${sy.toFixed(1)} C ${c1x.toFixed(1)} ${sy.toFixed(1)}, ${c2x.toFixed(1)} ${ey.toFixed(1)}, ${ex.toFixed(1)} ${ey.toFixed(1)}`);

            const pill = svg.querySelector(`g[data-pill-from="${CSS.escape(fromId)}"][data-pill-to="${CSS.escape(toId)}"]`);
            if (pill) {
                const baseMx = parseFloat(pill.getAttribute("data-pill-mx") || "0");
                const baseMy = parseFloat(pill.getAttribute("data-pill-my") || "0");
                const mx = (sx + ex) / 2;
                const my = (sy + ey) / 2;
                pill.setAttribute("transform", `translate(${(mx - baseMx).toFixed(1)}, ${(my - baseMy).toFixed(1)})`);
            }
        }
    },

    _applyAllNodeOffsets: function (svg, offsets) {
        if (!svg) return;
        const nodes = svg.querySelectorAll(".mm-draggable[data-node-id]");
        for (const node of nodes) {
            const id = node.getAttribute("data-node-id");
            const off = offsets[id];
            if (off && (off.dx || off.dy)) {
                node.setAttribute("transform", `translate(${off.dx.toFixed(1)}, ${off.dy.toFixed(1)})`);
            } else {
                node.removeAttribute("transform");
            }
        }
        this._rerouteEdges(svg, offsets);
    },

    initMindMap: function (viewportId, svgId, layoutKey, snapToGrid) {
        const viewport = document.getElementById(viewportId);
        const svg = svgId ? document.getElementById(svgId) : viewport?.querySelector("svg");
        if (!viewport) return;

        let state = this._mindMaps[viewportId];
        if (state && state.el === viewport) {
            state.svgId = svgId || state.svgId;
            state.layoutKey = layoutKey || state.layoutKey;
            state.snapToGrid = !!snapToGrid;
            state.offsets = this._loadNodeOffsets(state.layoutKey);
            this._applyTransform(viewportId);
            this._applyAllNodeOffsets(svg, state.offsets);
            return;
        }

        state = {
            el: viewport,
            svgId: svgId || (svg ? svg.id : null),
            layoutKey: layoutKey || "default",
            snapToGrid: !!snapToGrid,
            offsets: this._loadNodeOffsets(layoutKey || "default"),
            x: 0,
            y: 0,
            scale: 1,
            dragging: false,
            startX: 0,
            startY: 0,
            nodeDrag: null,
            suppressClickUntil: 0
        };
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

        // Suppress synthetic click immediately after a node drag so Blazor onclick does not fire
        viewport.addEventListener("click", (e) => {
            if (performance.now() < state.suppressClickUntil) {
                e.stopPropagation();
                e.preventDefault();
            }
        }, true);

        viewport.addEventListener("pointerdown", (e) => {
            if (e.button !== 0) return;
            if (e.target.closest("button, a, input, select")) return;

            const nodeEl = e.target.closest(".mm-draggable[data-node-id]");
            const activeSvg = state.svgId ? document.getElementById(state.svgId) : viewport.querySelector("svg");

            if (nodeEl && activeSvg) {
                const nodeId = nodeEl.getAttribute("data-node-id");
                const ctm = activeSvg.getScreenCTM();
                const invCtm = ctm ? ctm.inverse() : null;
                const pt = activeSvg.createSVGPoint();
                pt.x = e.clientX;
                pt.y = e.clientY;
                const startSvg = invCtm ? pt.matrixTransform(invCtm) : { x: e.clientX, y: e.clientY };
                const prev = state.offsets[nodeId] || { dx: 0, dy: 0 };

                state.nodeDrag = {
                    nodeEl,
                    nodeId,
                    svg: activeSvg,
                    invCtm,
                    startClientX: e.clientX,
                    startClientY: e.clientY,
                    startSvgX: startSvg.x,
                    startSvgY: startSvg.y,
                    origDx: prev.dx || 0,
                    origDy: prev.dy || 0,
                    moved: false
                };
                viewport.setPointerCapture(e.pointerId);
                return;
            }

            // Otherwise pan the canvas
            state.dragging = true;
            state.startX = e.clientX - state.x;
            state.startY = e.clientY - state.y;
            viewport.classList.add("is-dragging");
            viewport.setPointerCapture(e.pointerId);
        });

        viewport.addEventListener("pointermove", (e) => {
            if (state.nodeDrag) {
                const nd = state.nodeDrag;
                const dist = Math.hypot(e.clientX - nd.startClientX, e.clientY - nd.startClientY);
                if (!nd.moved && dist < 4) return;
                if (!nd.moved) {
                    nd.moved = true;
                    nd.nodeEl.classList.add("is-node-dragging");
                }

                const pt = nd.svg.createSVGPoint();
                pt.x = e.clientX;
                pt.y = e.clientY;
                const curSvg = nd.invCtm ? pt.matrixTransform(nd.invCtm) : { x: e.clientX, y: e.clientY };
                let dx = nd.origDx + (curSvg.x - nd.startSvgX);
                let dy = nd.origDy + (curSvg.y - nd.startSvgY);

                if (state.snapToGrid) {
                    dx = Math.round(dx / 16) * 16;
                    dy = Math.round(dy / 16) * 16;
                }

                state.offsets[nd.nodeId] = { dx, dy };
                nd.nodeEl.setAttribute("transform", `translate(${dx.toFixed(1)}, ${dy.toFixed(1)})`);
                this._rerouteEdges(nd.svg, state.offsets);
                return;
            }

            if (!state.dragging) return;
            state.x = e.clientX - state.startX;
            state.y = e.clientY - state.startY;
            this._applyTransform(viewportId);
        });

        const endPointer = (e) => {
            if (state.nodeDrag) {
                const nd = state.nodeDrag;
                nd.nodeEl.classList.remove("is-node-dragging");
                if (nd.moved) {
                    this._saveNodeOffsets(state.layoutKey, state.offsets);
                    state.suppressClickUntil = performance.now() + 260;
                }
                state.nodeDrag = null;
                try { viewport.releasePointerCapture(e.pointerId); } catch {}
                return;
            }
            if (!state.dragging) return;
            state.dragging = false;
            viewport.classList.remove("is-dragging");
            try { viewport.releasePointerCapture(e.pointerId); } catch {}
        };
        viewport.addEventListener("pointerup", endPointer);
        viewport.addEventListener("pointercancel", endPointer);

        this._applyTransform(viewportId);
        this._applyAllNodeOffsets(svg, state.offsets);
    },

    setMindMapSnap: function (viewportId, snapToGrid) {
        const state = this._mindMaps[viewportId];
        if (state) state.snapToGrid = !!snapToGrid;
    },

    resetMindMapNodes: function (viewportId, svgId, layoutKey) {
        const state = this._mindMaps[viewportId];
        const key = layoutKey || state?.layoutKey || "default";
        try { localStorage.removeItem(this._layoutStorageKey(key)); } catch {}
        if (state) state.offsets = {};
        const svg = svgId ? document.getElementById(svgId) : state?.el?.querySelector("svg");
        this._applyAllNodeOffsets(svg, {});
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
