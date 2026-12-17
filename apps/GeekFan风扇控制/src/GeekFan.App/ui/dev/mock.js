// Browser-only stand-in for the WebView2 host + service, replaying recorded sensor data.
// Not shipped with the app. Try ?state=firmware|conflict|bios|offline|dryrun|emergency.
// GPU memory: ?gpu=spill (card full, ~1 GB overflowing to RAM), ?gpu=normal, or leave it out to watch it
// climb into an overflow and back every 40 s. ?procs=many adds a crowd of small programs to both maps.
import { SAMPLE } from "./sample.js";

const DEFAULT_POLICY = {
  minRpm: 1500,
  maxRpm: 5300,
  cpuCurve: [[30, 1500], [35, 1600], [40, 1700], [45, 1800], [50, 2100], [55, 2500], [60, 3000], [65, 3400], [70, 3900], [75, 4500], [80, 4900], [85, 5200], [90, 5300]].map(([x, rpm]) => ({ x, rpm })),
  gpuCurve: [[30, 1500], [35, 1600], [40, 1700], [45, 1800], [50, 2100], [55, 2500], [60, 3000], [65, 3500], [70, 4200], [75, 4800], [80, 5200], [85, 5300]].map(([x, rpm]) => ({ x, rpm })),
  powerCurve: [[90, 2200], [100, 4300], [120, 5000], [135, 5300]].map(([x, rpm]) => ({ x, rpm })),
  spikeFilterSeconds: 2.5,
  sustainSeconds: 2,
  hysteresisC: 3,
  heavyLoadWatts: 95,
  fastRiseRpmPerSecond: 800,
  normalRiseRpmPerSecond: 150,
  holdSeconds: 15,
  fallRpmPerSecond: 60,
  deadbandRpm: 200,
  cpuEmergencyC: 95,
  gpuEmergencyC: 87,
  emergencyRawMarginC: 3,
};

const scenario = new URLSearchParams(location.search).get("state") ?? "custom";
const gpuScenario = new URLSearchParams(location.search).get("gpu") ?? "cycle";
const manyProcs = new URLSearchParams(location.search).get("procs") === "many";

export class MockBridge {
  constructor() {
    this.handlers = [];
    this.index = 0;
    this.config = {
      version: 1,
      enabled: scenario !== "firmware",
      dryRun: scenario === "dryrun",
      pollIntervalMs: 500,
      trustedBiosVersions: ["P5CN31WW"],
      telemetryEnabled: true,
      telemetryRetentionDays: 7,
      policy: structuredClone(DEFAULT_POLICY),
    };
    this.mode = scenario === "firmware" ? "intelligent" : "geek";
    this.autostart = false;
    this.support = scenario === "bios" ? "unverifiedBios" : "verified";
    this.powers = [];
    // sharedMB: how much of the program's discrete-GPU memory sits in shared (system) memory.
    const prog = (name, count, discreteMB, integratedMB, util, gpu, isProtected = false, chromium = false, sharedMB = 0) =>
      ({ name, count, discreteMB, integratedMB, util, gpu, target: null, protected: isProtected, chromium, switching: false, sharedMB });
    const spill = gpuScenario === "spill";
    this.gpu = {
      exclusive: false,
      programs: [
        prog("TrainSimWorld", 1, spill ? 5800 : 4590, 0, spill ? 97 : 61, "discrete", false, false, spill ? 640 : 60),
        prog("dwm", 1, 1309, 80, 4, "discrete", true, false, 80),
        ...(spill ? [prog("Photoshop", 1, 800, 0, 12, "discrete", false, false, 260)] : []),
        prog("steamwebhelper", 7, 249, 0, 0, "discrete", false, true, spill ? 40 : 9), prog("ChatGPT", 13, 190, 0, 0, "discrete", false, true, spill ? 30 : 8),
        prog("1Password", 6, 183, 0, 0, "discrete", false, true, 7), prog("Weixin", 2, 173, 0, 0, "discrete", false, false, spill ? 25 : 13),
        prog("NVIDIA Overlay", 5, 152, 0, 0, "discrete", false, true, spill ? 18 : 12), prog("msedgewebview2", 4, 129, 0, 0, "discrete", true, false, 9),
        prog("Teams", 2, 0, 210, 6, "integrated", false, true), prog("Code", 4, 0, 96, 2, "integrated", false, true),
        prog("msedge", 3, 19, 52, 1, "integrated", false, true), prog("CrossDeviceResume", 1, 0, 16, 0, "integrated"),
      ],
      adapters: [
        { kind: "discrete", name: "NVIDIA GeForce RTX 4060 Laptop GPU", util: spill ? 97 : 62, dedicatedUsedMB: spill ? 7790 : 5850, dedicatedTotalMB: 7956, sharedUsedMB: spill ? 1060 : 310, sharedTotalMB: 48860, spilling: spill, processes: [] },
        { kind: "integrated", name: "Intel(R) UHD Graphics", util: 3, dedicatedUsedMB: 0, dedicatedTotalMB: 128, sharedUsedMB: 120, sharedTotalMB: 48860, processes: [] },
      ],
    };
    if (manyProcs) {
      const small = ["Discord", "Spotify", "Notion", "Slack", "Obsidian", "OneDrive", "Zoom", "WeChatAppEx", "QQ", "DingTalk", "Feishu", "Telegram",
        "PowerToys", "Everything", "Snipaste", "avpui", "SearchHost", "StartMenuExperienceHost", "TextInputHost", "ShellExperienceHost",
        "Widgets", "PhoneExperienceHost", "GameBar", "RtkAudUService64"];
      small.forEach((name, i) => this.gpu.programs.push(prog(name, 1 + (i % 4), 18 + ((i * 37) % 160), 0, i % 3, "discrete", i % 7 === 0, i % 2 === 0, (i * 13) % 40)));
      ["Copilot", "Clipchamp", "Photos", "Terminal", "Calculator", "Outlook", "Paint", "Notepad", "SnippingTool", "Settings"].forEach((name, i) =>
        this.gpu.programs.push(prog(name, 1 + (i % 3), 0, 12 + ((i * 29) % 120), i % 4, "integrated", i === 9, i % 2 === 0)));
    }
    this.syncProcesses();
  }

  // The app's adapters carry each process's dedicated / shared split (GpuMonitor); derive it from the programs.
  syncProcesses() {
    for (const a of this.gpu.adapters) {
      a.processes = this.gpu.programs
        .filter((p) => (a.kind === "discrete" ? p.discreteMB : p.integratedMB) > 0)
        .map((p) => {
          const mb = a.kind === "discrete" ? p.discreteMB : p.integratedMB;
          const shared = a.kind === "discrete" ? Math.min(mb, p.sharedMB ?? 0) : mb;
          return { name: p.name, count: p.count, dedicatedMB: mb - shared, sharedMB: shared, util: p.util, protected: p.protected };
        });
    }
  }

  tickGpu() {
    for (const p of this.gpu.programs) {
      p.util = Math.max(0, Math.min(100, Math.round(p.util + (Math.random() - 0.5) * (p.util > 20 ? 8 : 2))));
      if (p.gpu === "discrete") p.discreteMB = Math.max(8, Math.round(p.discreteMB * (1 + (Math.random() - 0.5) * 0.06)));
      else p.integratedMB = Math.max(4, Math.round(p.integratedMB * (1 + (Math.random() - 0.5) * 0.06)));
    }
    for (const a of this.gpu.adapters) {
      a.util = Math.max(0, Math.min(100, a.util + (Math.random() - 0.5) * (a.kind === "discrete" ? 16 : 4)));
    }
    this.syncProcesses();
    this.emit({ type: "app.gpu", data: this.gpu });
  }

  // Like the app's 1 s memory watch: climbs until the card is full and memory spills to RAM, then frees it.
  tickGpuMem() {
    const d = this.gpu.adapters.find((a) => a.kind === "discrete");
    if (gpuScenario === "spill" || gpuScenario === "normal") {
      const jitter = Math.round((Math.random() - 0.5) * 40);
      d.dedicatedUsedMB = (gpuScenario === "spill" ? 7790 : 5850) + (gpuScenario === "spill" ? Math.min(0, jitter) : jitter);
      d.sharedUsedMB = gpuScenario === "spill" ? 1060 + jitter : 310;
      d.spilling = d.dedicatedUsedMB >= d.dedicatedTotalMB * 0.9 && d.sharedUsedMB >= 512;
      const { dedicatedUsedMB, dedicatedTotalMB, sharedUsedMB, spilling } = d;
      return this.emit({ type: "app.gpuMem", data: { dedicatedUsedMB, dedicatedTotalMB, sharedUsedMB, spilling } });
    }
    this.memPhase = ((this.memPhase ?? 0) + 1) % 40;
    const up = this.memPhase < 20;
    d.dedicatedUsedMB = up ? Math.min(7700, 6200 + this.memPhase * 90) : 6200;
    d.sharedUsedMB = up && this.memPhase > 14 ? 300 + (this.memPhase - 14) * 150 : 300;
    d.spilling = d.dedicatedUsedMB >= d.dedicatedTotalMB * 0.9 && d.sharedUsedMB >= 512;
    const { dedicatedUsedMB, dedicatedTotalMB, sharedUsedMB, spilling } = d;
    this.emit({ type: "app.gpuMem", data: { dedicatedUsedMB, dedicatedTotalMB, sharedUsedMB, spilling } });
  }

  on(handler) {
    this.handlers.push(handler);
  }

  emit(message) {
    setTimeout(() => this.handlers.forEach((h) => h(structuredClone(message))), 20);
  }

  post(message) {
    if (message.type === "app.ready") return this.start();
    if (message.type === "app.setAutostart") {
      this.autostart = message.enabled;
      return this.emit({ type: "app.settings", data: { autostart: this.autostart, version: "1.0.0" } });
    }
    if (message.type === "app.setGpuExclusive") {
      this.gpu.exclusive = message.enabled;
      if (!message.enabled) {
        for (const p of this.gpu.programs) {
          if (p.target && p.chromium) p.gpu = p.target === "integrated" ? "discrete" : "integrated";
          p.target = null;
        }
      }
      this.emit({
        type: "app.gpuChanged",
        title: message.enabled ? "独显独占已开启" : "独显独占已关闭",
        detail: message.enabled ? "现在可以在显卡页把程序在独显和核显两列之间拖动。关闭独显独占或重启电脑后全部恢复。" : "所有程序已恢复原来的显卡设置。",
      });
      return this.emit({ type: "app.gpu", data: this.gpu });
    }
    if (message.type === "app.gpuMove") {
      const p = this.gpu.programs.find((x) => x.name === message.name);
      if (!p) return;
      p.target = message.toIntegrated ? "integrated" : "discrete";
      if (p.chromium) {
        p.switching = true;
        setTimeout(() => {
          p.switching = false;
          p.gpu = p.target;
          [p.discreteMB, p.integratedMB] = p.gpu === "integrated" ? [19, p.discreteMB + p.integratedMB] : [p.discreteMB + p.integratedMB, 0];
          this.emit({ type: "app.gpu", data: this.gpu });
        }, 1500);
      }
      this.emit({
        type: "app.gpuChanged",
        title: message.toIntegrated ? "切到核显" : "切到独显",
        detail: p.chromium ? `${p.name} 已切换，程序没有关闭。` : `${p.name} 要重新打开才会切换。`,
      });
      return this.emit({ type: "app.gpu", data: this.gpu });
    }
    if (message.type === "app.endProcess") {
      const gone = this.gpu.programs.find((p) => p.name === message.name);
      this.gpu.programs = this.gpu.programs.filter((p) => p.name !== message.name);
      this.emit({ type: "app.processEnded", name: message.name, text: `已结束 ${message.name}（${gone?.count ?? 1} 个进程）`, ok: true });
      return this.emit({ type: "app.gpu", data: this.gpu });
    }
    if (message.type.startsWith("app.")) return;
    const reply = (ok, data, error) => this.emit({ type: "result", id: message.id, ok, data, error });
    const sendConfig = () => {
      this.emit({ type: "config", data: this.config });
      reply(true, this.config);
    };
    switch (message.type) {
      case "setEnabled":
        this.config.enabled = message.payload.enabled;
        return sendConfig();
      case "saveConfig":
        this.config = structuredClone(message.payload);
        return sendConfig();
      case "resetPolicy":
        this.config.policy = structuredClone(DEFAULT_POLICY);
        return sendConfig();
      case "trustBios":
        this.support = "verified";
        return sendConfig();
      case "switchMode":
        return setTimeout(() => {
          this.mode = message.payload.mode;
          reply(true, null);
        }, 600);
      default:
        return reply(false, null, `未知请求：${message.type}`);
    }
  }

  start() {
    if (scenario === "offline") {
      this.emit({ type: "connection", connected: false, error: "没有找到 GeekFan 后台服务。" });
      return;
    }
    this.emit({ type: "connection", connected: true, error: null });
    this.emit({ type: "app.settings", data: { autostart: this.autostart, version: "1.0.0" } });
    this.emit({ type: "config", data: this.config });
    this.emit({ type: "app.gpu", data: this.gpu });
    if (!this.gpuTimer) this.gpuTimer = setInterval(() => this.tickGpu(), 2000);
    if (!this.memTimer) this.memTimer = setInterval(() => this.tickGpuMem(), 1000);
    const now = Date.now();
    const history = [];
    for (let i = 300; i > 0; i--) {
      const row = SAMPLE[(this.index + SAMPLE.length - i * 2) % SAMPLE.length];
      history.push({ t: now - i * 1000, cpu: row[0], gpu: row[1], cpuW: row[2], gpuW: row[3], target: row[4], fan: row[4], custom: true });
    }
    this.emit({ type: "history", data: history });
    if (!this.timer) this.timer = setInterval(() => this.tick(), 500);
    this.tick();
  }

  tick() {
    const row = SAMPLE[this.index % SAMPLE.length];
    const next = SAMPLE[(this.index + 4) % SAMPLE.length];
    this.index++;
    const [cpu, gpu, cpuW, gpuW, fan] = row;
    const total = (cpuW ?? 0) + (gpuW ?? 0);
    this.powers.push(total);
    if (this.powers.length > 4) this.powers.shift();
    const sustained = Math.min(...this.powers);
    const emergency = scenario === "emergency";
    const blocker =
      !this.config.enabled ? "disabled"
      : this.support !== "verified" ? "unverifiedBios"
      : scenario === "conflict" ? "conflictingProcess"
      : scenario === "sensors" ? "sensorsUnavailable"
      : this.mode !== "geek" ? "notGeekMode"
      : "none";
    const custom = blocker === "none";
    const driver = emergency ? "emergency" : sustained >= 95 ? "power" : next[4] < fan - 150 ? "hold" : fan <= 1600 ? "floor" : "temperature";
    this.emit({
      type: "status",
      data: {
        time: new Date().toISOString(),
        mode: this.mode,
        state: custom ? "custom" : "firmware",
        blocker,
        enabled: this.config.enabled,
        dryRun: this.config.dryRun,
        cpuTempC: emergency ? 97 : cpu,
        gpuTempC: gpu,
        cpuPowerW: cpuW,
        gpuPowerW: gpuW,
        filteredCpuC: emergency ? 96.5 : cpu,
        sustainedPowerW: sustained,
        targetRpm: emergency ? 5300 : next[4],
        driver,
        heavyLoad: sustained >= 95,
        fan1Rpm: fan,
        fan2Rpm: fan - 20,
        onAcPower: true,
        device: { manufacturer: "LENOVO", model: "21N5", family: "ThinkBook 16p G5 IRX", biosVersion: this.support === "verified" ? "P5CN31WW" : "P5CN33WW", boardProduct: "LNVNB161216" },
        support: this.support,
        conflictingProcess: scenario === "conflict" ? "ThinkBookToolkit" : null,
        faultCount: 1,
        lastError: scenario === "sensors"
          ? "传感器初始化失败：Could not load file or assembly 'Mono.Posix.NETStandard'.（30 秒后重试）"
          : "写入风扇转速失败：等待 EC 响应超时。",
        lastErrorAt: new Date(Date.now() - 1000 * 60 * 42).toISOString(),
      },
    });
  }
}
