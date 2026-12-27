// LocalVision stability page. Renders /v1/server/stability with textContent only (no HTML from data).
(function () {
    "use strict";

    const query = new URLSearchParams(window.location.search);
    const api = "v1/server/stability" + (query.toString() ? "?" + query.toString() : "");
    const statusText = { pass: "Pass", fail: "Fail", pending: "Pending", manual: "Manual" };
    const eventText = {
        "server-started": "Server started",
        "worker-exited": "Worker stopped unexpectedly",
        "startup-failed": "Warmup failed",
        "worker-restarted": "Worker restarted and warm",
        "shedding-started": "Memory high: turning requests away",
        "shedding-stopped": "Memory settled: accepting requests"
    };

    function el(tag, text, className) {
        const node = document.createElement(tag);
        if (text !== undefined && text !== null) node.textContent = String(text);
        if (className) node.className = className;
        return node;
    }

    function value(v, digits) {
        if (v === null || v === undefined) return "–";
        return typeof v === "number" ? v.toLocaleString(undefined, { maximumFractionDigits: digits ?? 0 }) : String(v);
    }

    function when(iso) {
        return new Date(iso).toLocaleString(undefined, { month: "short", day: "numeric", hour: "numeric", minute: "2-digit" });
    }

    function render(report) {
        const summary = document.getElementById("summary");
        summary.replaceChildren();
        const verdict = el("strong", statusText[report.verdict] ?? report.verdict, "verdict-" + report.verdict);
        const days = ((new Date(report.generatedUtc) - new Date(report.sinceUtc)) / 86400000).toFixed(1);
        summary.append(verdict, ` · ${days} of ${report.criteria.days} days since ${when(report.sinceUtc)} · updated ${when(report.generatedUtc)}`);

        const checks = document.getElementById("checks");
        checks.replaceChildren(...report.checks.map(c => {
            const li = el("li");
            li.append(el("span", statusText[c.status] ?? c.status, "badge " + c.status),
                      el("span", c.label, "label"), el("span", c.detail, "detail"));
            return li;
        }));

        const limit = report.criteria.normalPercent;
        const tbody = document.getElementById("days");
        tbody.replaceChildren(...report.days.slice().reverse().map(d => {
            const tr = el("tr");
            const cells = [
                [d.date], [value(d.averageMemoryMiB)], [value(d.peakMemoryMiB)],
                [value(d.peakPercentOfLimit, 1), d.peakPercentOfLimit !== null && d.peakPercentOfLimit >= limit],
                [value(d.requests)], [value(d.successPercent, 2), d.successPercent !== null && d.successPercent < report.criteria.successPercent],
                [value(d.averageLatencyMs)], [value(d.workerRestarts), d.workerRestarts > 0], [value(d.turnedAway), d.turnedAway > 0]
            ];
            for (const [text, bad] of cells) tr.append(el("td", text, bad ? "bad" : null));
            return tr;
        }));

        const events = document.getElementById("events");
        const items = report.events.slice().reverse().map(e => {
            const li = el("li");
            li.append(el("time", when(e.timeUtc)), eventText[e.kind] ?? e.kind);
            if (e.detail) li.append(" (" + e.detail + ")");
            return li;
        });
        events.replaceChildren(...(items.length ? items : [el("li", "None")]));

        document.getElementById("csv").href = api + (api.includes("?") ? "&" : "?") + "format=csv";
    }

    async function load() {
        try {
            const response = await fetch(api, { cache: "no-store" });
            if (!response.ok) throw new Error(await response.text() || response.statusText);
            render(await response.json());
        } catch (error) {
            const summary = document.getElementById("summary");
            summary.replaceChildren(el("span", "Couldn't load the report: " + error.message, "error"));
        }
    }

    load();
    setInterval(load, 5 * 60 * 1000);
}());
