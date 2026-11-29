const test = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const fs = require("node:fs");
const path = require("node:path");

const webroot = path.resolve(__dirname, "../../src/server/wwwroot");
const script = fs.readFileSync(path.join(webroot, "assets/telemetry.js"), "utf8");
const html = fs.readFileSync(path.join(webroot, "index.html"), "utf8");

function fixture() {
    const elements = new Map();
    const calls = [];
    const capturedUtc = "2026-11-28T20:00:00Z";
    const point = {minuteUtc:"2026-11-28T19:59:00Z", requests:4, failures:0, meanMs:120, maxMs:160};
    const resource = {timestampUtc:point.minuteUtc, cgroupCpuPercent:80, cgroupCpuQuotaCores:4,
        cgroupMemoryBytes:2147483648, workingSetBytes:268435456, cpuPercent:3};
    class Element {
        constructor(tag) { this.tag = tag; this.children = []; this.handlers = {}; this.attrs = {}; this.value = ""; }
        append(el) { this.children.push(el); if (this.tag === "select" && !this.value) this.value = el.value; }
        replaceChildren() { this.children = []; this.textContent = ""; if (this.tag === "select") this.value = ""; }
        setAttribute(key, val) { this.attrs[key] = val; }
        addEventListener(key, fn) { this.handlers[key] = fn; }
    }
    const byId = id => {
        assert.ok(html.includes('id="' + id + '"'), "Missing HTML element " + id);
        if (!elements.has(id)) elements.set(id, new Element(id === "performance-model" ? "select" : "div"));
        return elements.get(id);
    };
    let active = true, fail = false;
    byId("performance-panel").classList = {contains: () => active};
    byId("performance-window").value = "60";
    const document = {hidden:false, getElementById:byId, createElement:tag=>new Element(tag),
        createElementNS:(_,tag)=>new Element(tag), addEventListener() {}};
    let initialize, poll;
    vm.runInNewContext(script, {
        document, window:{addEventListener:(_,fn)=>{initialize=fn;}},
        apiServiceUrl:"http://localhost:32169", AbortSignal,
        setInterval:fn=>{poll=fn;},
        fetch:async url=>{
            calls.push(url);
            const data = url.includes("/history?") ? {capturedUtc, points:[point]} :
                url.includes("/resources?") ? {capturedUtc, uptimeSeconds:600, points:[resource]} :
                {series:{"IPcam-general":{requests:4, failures:0, meanMs:120,p95UpperBoundMs:150,maxMs:160}}};
            return {ok:!fail, status:503, json:async()=>data};
        }
    });
    initialize();
    return {byId, calls, document, poll, setActive:v=>active=v, setFail:v=>fail=v,
        refresh:()=>byId("performance-refresh").handlers.click()};
}

test("visible refresh renders statistics, quota and charts", async () => {
    const f = fixture();
    await f.refresh();
    assert.equal(f.calls.length, 3);
    assert.match(f.calls[2], /series=IPcam-general&minutes=60/);
    assert.equal(f.byId("performance-cpu").textContent, "80%");
    assert.match(f.byId("performance-quota").textContent, /20% of 4-core quota/);
    assert.equal(f.byId("performance-memory").textContent, "2 GiB");
    assert.equal(f.byId("performance-series").children.length, 1);
    assert.equal(f.byId("performance-history").children.length, 1);
    for (const id of ["latency","cpu","memory"]) {
        const svg = f.byId("performance-" + id + "-chart").children[0];
        assert.equal(svg.tag, "svg");
        assert.ok(svg.children.some(el=>el.tag==="circle"));
    }
});

test("hidden tab or document performs no telemetry requests", async () => {
    const f = fixture();
    f.setActive(false);
    await f.refresh();
    f.poll();
    f.setActive(true);
    f.document.hidden = true;
    await f.refresh();
    assert.equal(f.calls.length, 0);
});

test("HTTP errors are presented as stale rather than valid live data", async () => {
    const f = fixture();
    f.setFail(true);
    await f.refresh();
    assert.match(f.byId("performance-status").textContent, /unavailable.*stale/);
});
