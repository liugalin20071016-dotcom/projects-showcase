# 给后续 AI/开发者的说明

- 协议真源：`protocol/PROTOCOL.md`。改了 C 侧协议或配置格式 → 运行 `pwsh scripts/test-host.ps1` 重新生成 `protocol/test-vectors.json` → `cd web; npm test` 必须仍通过。
- 平台无关逻辑放 `firmware/common/src`（可在主机上测试）；Zephyr 专用代码放 `firmware/common/zephyr` 或各 app 的 `src`。
- 核心安全规则（不可删）：任何断链/超时/模式切换/电量过低/重启前都要释放全部按键；宏不能无限循环；配置先校验 CRC 和范围，先存储成功再生效。
- 构建：`. scripts/env.ps1; scripts/build-firmware.ps1 [-Only name]`，日志在 `release/logs`。只有 tx 目标有 1 条警告（CONFIG_ESB_MPSL_TIMESLOT 是实验特性），新增警告要处理。
- 不要伪造实物测试结果；`docs/05-测试与验收.md` 里的结果只能由真人实测后填写。
- 所有工具与缓存在 D 盘（`D:\Agent\Apps`）。
