# SIFA Wireless Studio（网页配置器）

Vue 3 + TypeScript + Vite，WebHID。只负责编辑配置，不参与实时游戏输入；关掉网页后设备独立工作。

## 使用
- 需要 Chrome 或 Edge（WebHID），并在安全上下文打开：`https://` 或 `http://localhost`。直接双击 `file://` 打开 `dist/index.html` 时 WebHID 不可用（模拟设备可用）。
- 本地运行：`npm ci` → `npm run build` → `npx vite preview`，浏览器打开显示的 localhost 地址。
- 也可以把 `dist/` 整个目录放到任意静态 https 网站（`base: './'`，不依赖服务器、账号）。

## 开发
```powershell
$env:npm_config_cache = 'D:\Agent\Apps\npm-cache'
npm ci
npm run dev      # 开发服务器
npm test         # vitest：协议字节与固件测试向量逐字节比对 + 传输层/模拟设备
npm run build    # vue-tsc 类型检查 + 生产构建
```

## 结构
- `src/protocol/`：CRC、配置块、CP 帧、64 字节报告分片/重组、应答解析、HID usage 表、JSON 导入导出（规范：`../protocol/PROTOCOL.md`）。
- `src/transport/`：`CpClient`（串行化、txn 匹配、超时、等待踏板提示）、`SifaDevice`（高层 API）、`WebHidPipe`（真实硬件）、`MockPipe`（**模拟设备**，界面紫色横幅醒目标注，数据是假的）。
- `tests/vectors.test.ts` 读取 `../protocol/test-vectors.json`（由固件 C 代码生成）。改协议后先运行 `scripts/test-host.ps1` 重新生成向量。

## 已知限制
- BLE 下无线改键（Web Bluetooth）未实现：BLE 模式请用 USB 线连踏板配置。
- 依赖版本在 package.json 中固定，见 package-lock.json。
