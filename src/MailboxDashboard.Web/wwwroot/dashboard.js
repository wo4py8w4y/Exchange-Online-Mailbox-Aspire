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
    }
};
