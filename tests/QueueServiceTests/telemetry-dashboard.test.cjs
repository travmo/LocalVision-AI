const test = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const fs = require("node:fs");
const path = require("node:path");

const webroot = path.resolve(__dirname, "../../src/server/wwwroot");
const script = fs.readFileSync(path.join(webroot, "assets/telemetry.js"), "utf8");
const html = fs.readFileSync(path.join(webroot, "index.html"), "utf8");

function fixture(options = {}) {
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
        getScreenCTM() { return {inverse:()=>({})}; }
        createSVGPoint() { return {x:0,y:0,matrixTransform(){return {x:this.x,y:this.y};}}; }
    }
    const byId = id => {
        assert.ok(html.includes('id="' + id + '"'), "Missing HTML element " + id);
        if (!elements.has(id)) elements.set(id, new Element(id === "performance-model" ? "select" : "div"));
        return elements.get(id);
    };
    let active = true, fail = false, overviewActive = false;
    byId("status-panel").classList = {contains: () => overviewActive};
    byId("performance-panel").classList = {contains: () => active};
    byId("performance-window").value = "60";
    const document = {hidden:false, getElementById:byId, createElement:tag=>new Element(tag),
        createElementNS:(_,tag)=>new Element(tag), addEventListener() {}};
    let initialize, poll, overviewPoll;
    vm.runInNewContext(script, {
        document, window:{addEventListener:(_,fn)=>{initialize=fn;}},
        apiServiceUrl:"http://localhost:32169", AbortSignal,
        setInterval:(fn, interval)=>{if (interval === 15000) overviewPoll=fn; else poll=fn;},
        fetch:async url=>{
            calls.push(url);
            const data = url.endsWith("/memory-trends") ? (options.trends || {capturedUtc, incomplete:false, workers:[]}) : url.includes("/archive?") ? (options.archive || {capturedUtc, intervalSeconds:60, series:[], latency:[], resources:[]}) : url.includes("/history?") ? {capturedUtc, points:options.history || [point]} :
                url.includes("/resources?") ? {capturedUtc, uptimeSeconds:600, points:options.resources || [resource]} :
                {visionTotals:options.totals || {requests:12345,successes:12344,failures:1,meanMs:94.5},series:options.series || {[options.key || "IPcam-general"]:{requests:4, failures:0, meanMs:120,p95UpperBoundMs:150,maxMs:160}}};
            return {ok:!fail, status:503, json:async()=>data};
        }
    });
    initialize();
    return {byId, calls, document, poll, overviewPoll, setOverview:v=>overviewActive=v, setActive:v=>active=v, setFail:v=>fail=v,
        refresh:()=>byId("performance-refresh").handlers.click()};
}

test("visible refresh renders statistics, quota and charts", async () => {
    const f = fixture();
    await f.refresh();
    assert.equal(f.calls.length, 5);
    assert.match(f.calls[3], /series=IPcam-general&minutes=60/);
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

const stamp = minutes => new Date(Date.parse("2026-11-28T20:00:00Z") - minutes * 60000).toISOString();
const latency = (age, requests, meanMs, failures=0) => ({minuteUtc:stamp(age), requests, meanMs, maxMs:meanMs, failures});
const ram = (age, gib, limit=8) => ({timestampUtc:stamp(age), cgroupMemoryBytes:gib*1073741824, cgroupMemoryLimitBytes:limit*1073741824});
const warnings = f => f.byId("performance-indicators").children.map(el=>el.textContent).join("\n");

test("insufficient data does not trigger a health claim or warning", async () => {
    const f = fixture();
    await f.refresh();
    assert.equal(warnings(f), "");
    assert.match(f.byId("performance-indicators").textContent, /Collecting sufficient samples/);
});

test("weighted recent latency and failure rate trigger distinct warnings", async () => {
    const f = fixture({history:[latency(30,40,100),latency(8,10,100),latency(1,30,300,4)]});
    await f.refresh();
    assert.match(warnings(f), /250 ms versus 100 ms/);
    assert.match(warnings(f), /failure rate is 10%/);
});

test("small latency changes and sparse failures remain below threshold", async () => {
    const f = fixture({history:[latency(30,40,40),latency(1,40,65,2)]});
    await f.refresh();
    assert.equal(warnings(f),"");
    assert.match(f.byId("performance-indicators").textContent,/No configured warning thresholds exceeded/);
});

test("queue timeout events warn without treating event-only series as failure rates", async () => {
    const f = fixture({key:"queue:test:response-timeout",history:[latency(1,3,1000,3)]});
    await f.refresh();
    assert.match(warnings(f),/3 events/);
    assert.doesNotMatch(warnings(f),/failure rate/);
});

test("sustained memory pressure and growth produce advisory warnings", async () => {
    const f = fixture({resources:[...Array.from({length:5},(_,i)=>ram(55-i,4)),
        ...Array.from({length:5},(_,i)=>ram(5-i,7))]});
    await f.refresh();
    assert.match(warnings(f),/85%/);
    assert.match(warnings(f),/not necessarily a leak/);
});

test("isolated memory spike does not trigger sustained pressure warning", async () => {
    const f = fixture({resources:[ram(5,2),ram(4,2),ram(3,2),ram(2,2),ram(1,7)]});
    await f.refresh();
    assert.equal(warnings(f),"");
});

test("dashboard does not initiate legacy upstream server update checks", () => {
    assert.doesNotMatch(html, /\bcheckForUpdates\s*\(/);
    assert.doesNotMatch(html, /setInterval\s*\(\s*checkForUpdates\b/);
    assert.match(html, /id="server-version"[^>]*Docker updates are managed externally/);
    assert.match(html, /startDashboardPoll\s*\(\s*getDownloadableModules\s*,\s*updateStatusFreqSec\s*\*\s*1000\s*\)/);
});

test("LocalVision dashboard identity retains compatibility and license links", () => {
    assert.match(html, /<title>LocalVision AI \| Inference Server<\/title>/);
    assert.match(html, /id="explorer-launcher"[^>]*href="explorer.html"/);
    assert.match(html, /id="lv-about"/);
    assert.match(html, /independently maintained modified fork of CodeProject\.AI Server/);
    assert.match(html, /LICENCE\.md/);
    assert.match(html, /THIRD-PARTY-NOTICES\.md/);
    assert.doesNotMatch(html, /googletagmanager|fonts\.googleapis\.com|fonts\.gstatic\.com/);
});

test("LocalVision Explorer retains inference controls and local branding", () => {
    const explorer = fs.readFileSync(path.join(webroot, "explorer.html"), "utf8");
    assert.match(explorer, /<title>LocalVision AI \| Explorer<\/title>/);
    for (const id of ["serviceUrl", "serviceTimeoutSecTxt", "serverStatus", "myform", "DemoTabs", "imgPreview", "imgMask", "sndPreview"]) {
        assert.ok(explorer.includes('id="' + id + '"'), "Missing Explorer control: " + id);
    }
    assert.match(explorer, /assets\/explorer\.js/);
    assert.match(explorer, /index\.html#lv-about/);
    assert.doesNotMatch(explorer, /googletagmanager|fonts\.googleapis\.com|fonts\.gstatic\.com/);
});

test("Dashboard and Explorer load the same local branding stylesheet", () => {
    const explorer = fs.readFileSync(path.join(webroot, "explorer.html"), "utf8");
    const css = fs.readFileSync(path.join(webroot, "assets/localvision.css"), "utf8");
    for (const page of [html, explorer]) {
        assert.match(page, /href="assets\/localvision\.css\?v=\d+"/);
        assert.doesNotMatch(page, /\.lv-header\s*\{/);
    }
    const stylesheet = /href="(assets\/localvision\.css\?v=\d+)"/;
    assert.equal(html.match(stylesheet)[1], explorer.match(stylesheet)[1]);
    assert.match(css, /\.lv-header\s*\{/);
    assert.match(css, /@media \(max-width: 600px\)/);
    assert.doesNotMatch(css, /@import|https?:\/\//);
});

test("Status overview renders exact dedicated totals without adding timing series", async () => {
    const f = fixture();
    f.setActive(false);
    f.setOverview(true);
    await f.overviewPoll();
    assert.equal(f.calls.length, 1);
    assert.equal(f.byId("overview-requests").textContent, (12345).toLocaleString());
    assert.equal(f.byId("overview-successes").textContent, (12344).toLocaleString());
    assert.equal(f.byId("overview-failures").textContent, "1");
    assert.equal(f.byId("overview-mean").textContent, "94.5 ms");
    f.document.hidden = true;
    await f.overviewPoll();
    assert.equal(f.calls.length, 1);
});

test("Status overview marks failed refresh stale and preserves prior counts", async () => {
    const f = fixture();
    f.setOverview(true);
    await f.overviewPoll();
    f.setFail(true);
    await f.overviewPoll();
    assert.match(f.byId("overview-status").textContent, /unavailable.*stale/);
    assert.equal(f.byId("overview-requests").textContent, (12345).toLocaleString());
});

test("worker table handles new and legacy resource samples", async () => {
    const old = fixture();
    await old.refresh();
    assert.equal(old.byId("performance-workers").children.length, 0);
    assert.equal(old.byId("performance-workers-empty").hidden, false);
    const f = fixture({resources:[{timestampUtc:stamp(1), workerWorkingSetBytes:1073741824,
        workerCpuPercent:null, workers:[{moduleId:"YOLO",pid:123,workingSetBytes:1073741824,cpuPercent:null,observedReplacements:1}]}]});
    await f.refresh();
    const row = f.byId("performance-workers").children[0];
    assert.deepEqual(row.children.map(c=>c.textContent), ["YOLO","123","—","1 GiB","—","1"]);
    assert.equal(f.byId("performance-workers-empty").hidden, true);
});

test("archive history is combined with current data without altering live worker status", async () => {
    const f = fixture({archive:{capturedUtc:stamp(0),intervalSeconds:60,liveCoverageStartUtc:stamp(10),
        series:["IPcam-general"],latency:[latency(20,5,100)],resources:[ram(20,4)]}});
    await f.refresh();
    assert.equal(f.byId("performance-history").children.length,2);
    assert.equal(f.byId("performance-memory").textContent,"2 GiB");
    assert.match(f.byId("performance-history-resolution").textContent,/Historical interval: 1 min/);
});
test("30 day window keeps live queries bounded and displays archive resolution", async () => {
    const f = fixture({archive:{capturedUtc:stamp(0),intervalSeconds:3600,liveCoverageStartUtc:stamp(1440),
        series:["IPcam-general"],latency:[latency(1500,10,100)],resources:[ram(1500,4)]}});
    f.byId("performance-window").value="43200";
    await f.refresh();
    assert.ok(f.calls.some(u=>u.includes("/archive?minutes=43200")));
    assert.ok(f.calls.some(u=>u.includes("/resources?minutes=1440")));
    assert.match(f.byId("performance-history-resolution").textContent,/Historical interval: 60 min/);
});

test("memory trends distinguish insufficient history and growth advisories", async () => {
    const f = fixture({trends:{capturedUtc:stamp(0),incomplete:false,workers:[
        {moduleId:"YOLO",pid:45,baselineBytes:null,recentBytes:null,mibPerDay:null,changePercent:null,coveredHours:0,state:"insufficient-data"},
        {moduleId:"other",pid:46,baselineBytes:536870912,recentBytes:805306368,mibPerDay:64,changePercent:50,coveredHours:96,state:"growth-advisory"}
    ]}});
    await f.refresh();
    const rows = f.byId("performance-trends").children;
    assert.equal(rows.length,2);
    assert.equal(rows[0].children[4].textContent,"—");
    assert.equal(rows[0].children[7].textContent,"Insufficient data");
    assert.equal(rows[1].children[4].textContent,"+64 MiB/day");
    assert.equal(rows[1].children[7].textContent,"Sustained growth advisory");
    await f.refresh();
    assert.equal(f.calls.filter(u=>u.endsWith("/memory-trends")).length,1);
});

test("dashboard begins health and module polling immediately", () => {
    assert.match(html, /startDashboardPoll\(dashboardPing, pingFrequencySec \* 1000\)/);
    assert.match(html, /startDashboardPoll\(getModulesStatuses, updateStatusFreqSec \* 1000\)/);
    assert.doesNotMatch(html, /setInterval\(ping,/);
});
test("dashboard health probes bypass legacy backoff and require repeated failures", async () => {
    const source = fs.readFileSync(path.join(webroot,"assets/server.js"),"utf8");
    const status = {innerHTML:""};
    const responses = [false,false,true];
    let calls = 0;
    const ctx = vm.createContext({
        window:{location:{protocol:"http:",hostname:"localhost",port:"32168"}},
        document:{body:{classList:{contains:()=>true}},getElementById:id=>id==="serverStatus"?status:null},
        AbortController, setTimeout, clearTimeout, console,
        fetch:async()=>({ok:true,json:async()=>({success:responses[calls++],hostname:"local"})})
    });
    vm.runInContext(source,ctx);
    vm.runInContext("_fetchErrorDelaySec=15; _delayFetchCallUntil=new Date(Date.now()+15000)",ctx);
    await vm.runInContext("dashboardPing()",ctx);
    assert.match(status.innerHTML,/Connecting/);
    await vm.runInContext("dashboardPing()",ctx);
    assert.match(status.innerHTML,/Offline/);
    await vm.runInContext("dashboardPing()",ctx);
    assert.match(status.innerHTML,/Online/);
    assert.equal(calls,3);
});
test("dashboard polling avoids overlap and skips hidden pages", async () => {
    const source = fs.readFileSync(path.join(webroot,"assets/server.js"),"utf8");
    let tick, finish, calls=0;
    const ctx = vm.createContext({
        window:{location:{protocol:"http:",hostname:"localhost",port:"32168"}},
        document:{hidden:false},console,setInterval:fn=>{tick=fn;},
        task:()=>{calls++;return new Promise(resolve=>{finish=resolve;});}
    });
    vm.runInContext(source,ctx);
    vm.runInContext("startDashboardPoll(task,5000)",ctx);
    assert.equal(calls,1);
    await tick();
    assert.equal(calls,1);
    finish();
    await Promise.resolve(); await Promise.resolve();
    ctx.document.hidden=true;
    await tick();
    assert.equal(calls,1);
});

test("series groups preserve API keys and prioritize inference models", async () => {
    const f = fixture({key:"queue:example:wait",archive:{capturedUtc:"2026-11-28T20:00:00Z",intervalSeconds:60,series:["IPcam-general","IPcam-general:inference"],latency:[],resources:[]}});
    await f.refresh();
    const select = f.byId("performance-model");
    assert.equal(select.value,"IPcam-general");
    assert.deepEqual(select.children.map(g=>g.label),["Inference models","Internal timing and other metrics","Queue metrics"]);
    assert.equal(select.children[0].children[0].value,"IPcam-general");
    assert.match(select.children[0].children[0].textContent,/archive/);
});
test("small memory values display in MiB", async () => {
    const f=fixture();
    await f.refresh();
    assert.equal(f.byId("performance-process").textContent,"256 MiB");
});

test("chart hover uses plot hit area, displays recorded values and clears on leave", async () => {
    const f=fixture();
    await f.refresh();
    const host=f.byId("performance-latency-chart"), svg=host.children[0], details=host.children[1];
    const hit=svg.children.find(el=>el.tag==="rect" && el.attrs.tabindex==="0");
    assert.ok(hit);
    hit.handlers.pointermove({clientX:733,clientY:80});
    assert.match(details.textContent,/Mean: 120 ms/);
    assert.match(details.textContent,/Maximum: 160 ms/);
    hit.handlers.pointermove({clientX:300,clientY:80});
    assert.match(details.textContent,/No recorded sample/);
    hit.handlers.keydown({key:"ArrowRight",preventDefault(){}});
    assert.match(details.textContent,/Mean: 120 ms/);
    hit.handlers.pointerleave();
    assert.match(details.textContent,/Hover or tap/);
});

test("touch tap retains the selected sample without requiring a long press", async () => {
    const f=fixture();
    await f.refresh();
    const host=f.byId("performance-latency-chart"), svg=host.children[0], details=host.children[1];
    const hit=svg.children.find(el=>el.tag==="rect" && el.attrs.tabindex==="0");
    hit.handlers.pointerdown({pointerType:"touch",clientX:733,clientY:80});
    hit.handlers.pointerup({pointerType:"touch",clientX:733,clientY:80});
    hit.handlers.pointerleave();
    assert.match(details.textContent,/Mean: 120 ms/);
    let prevented=false;
    svg.handlers.contextmenu({preventDefault(){prevented=true;}});
    assert.equal(prevented,true);
    hit.handlers.pointercancel();
    assert.match(details.textContent,/Hover or tap/);
});
test("mobile chart uses taller proportions and fewer time labels", async () => {
    const f=fixture();
    f.byId("performance-latency-chart").clientWidth=320;
    await f.refresh();
    const svg=f.byId("performance-latency-chart").children[0];
    assert.equal(svg.attrs.viewBox,"0 0 320 220");
    assert.equal(svg.children.filter(el=>el.tag==="text" && el.attrs.y==="205").length,3);
    assert.equal(f.byId("performance-series").children[0].children[0].attrs["data-label"],"Series");
});

test("empty history series has an explicit disabled placeholder", async () => {
    const f=fixture({series:{}});
    await f.refresh();
    const select=f.byId("performance-model");
    assert.equal(select.disabled,true);
    assert.equal(select.value,"");
    assert.equal(select.children[0].textContent,"No series available");
    assert.ok(!f.calls.some(url=>url.includes("/history?")));
});
test("system summary extracts known fields without copying environment variables", () => {
    const source=fs.readFileSync(path.join(webroot,"assets/dashboard.js"),"utf8");
    const start=source.indexOf("const lvSystemFields");
    const end=source.indexOf("function renderSystemSummary",start);
    assert.ok(start>=0 && end>start);
    const context=vm.createContext({});
    vm.runInContext(source.slice(start,end),context);
    context.report="Server version: 2.9.6\nOperating System: Linux\nCPUs: Intel\n  8 logical processors\n.NET runtime: 9.0\nGlobal Environment variables:\nOperating System: secret\nTOKEN=private";
    const result=vm.runInContext("parseSystemSummary(report)",context);
    assert.equal(result.os,"Linux");
    assert.equal(result.cpu,"Intel");
    assert.equal(result.runtime,"9.0");
    assert.equal(Object.keys(result).length,4);
    assert.match(html,/id="lv-copy-diagnostics"/);
    assert.match(html,/Full server report \(private\)/);
});

test("mesh and module catalog retain explicit controls", () => {
    for(const id of ["showMeshRoutes","meshStatus","noCache","checkUpdates","install-verbosity","availableModules","moduleUpdateStatus","lv-catalog-status"])
        assert.match(html,new RegExp('id="'+id+'"'));
    assert.match(html,/updateMeshSetting\(event, 'Enable', false\)/);
    assert.match(html,/updateMeshSetting\(event, 'Enable', true\)/);
    const source=fs.readFileSync(path.join(webroot,"assets/dashboard.js"),"utf8");
    const mesh=source.slice(source.indexOf("async function getMeshStatus()"),source.indexOf("function toggleMeshRoutes"));
    assert.match(mesh,/state\(status\.acceptForwardedRequests\)/);
    assert.match(mesh,/state\(status\.allowRequestForwarding\)/);
    assert.doesNotMatch(mesh,/innerHTML/);
    assert.match(source,/el\.dataset\.fullValue \|\| el\.textContent/);
});
