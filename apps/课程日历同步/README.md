# Google 课程日历 → QQ 邮箱 / 自建 CalDAV → vivo 日历

> **12-16 起有两个目标**（`config.json` 的 `targets`）：QQ 邮箱，以及国内服务器上自建的 Radicale `https://cal.example.net:24445/`（说明见 `D:\Agent\claude\服务器集群\caldav\说明.md`）。两个互不影响，一个失败另一个照常同步，日志每行前面标 `[QQ]` / `[自建]`。自建的密码用 `Sync.cmd setup-home` 从服务器取（经隧道 + 1Password，不显示）。某个目标不想要了，在它那项里加 `"enabled": false`。自建目标设了 `"expand_all": true`：vivo 自带的 CalDAV 不会展开 Google 写法的重复规则，所以所有重复课都拆成单节再推。
> 同一天还修了计划任务：原来只有「登录时」触发器，要等下次登录才开始每 30 分钟重复；现在 `Install-Task.ps1` 多加一个「从现在开始每 30 分钟」触发器。

单向同步：Google「课程」日历是唯一数据源，脚本把它推到 QQ 邮箱的 CalDAV 日历，vivo 手机用 DAVx⁵ 从 QQ 拉取。

- QQ 目标日历里**来自 Google 的日程**（UID 以 `@google.com` 结尾，或曾由本脚本写入）会被新增、更新、删除；手机上改了也会被覆盖。
- 你自己在 QQ 日历里加的其他日程不会被动。
- 只用 Python 标准库。QQ 授权码和 Google 私密地址用 Windows DPAPI 加密存在 `secrets.dpapi`，只有当前 Windows 用户能解密，日志里不会出现这两样。
- 安全阈值：Google 拉回来是空的，或者一次要删掉超过一半的日程时，脚本会停下不写（确认无误可用 `sync --force`）。

## 第一次配置

1. **QQ 邮箱**：网页版 → 设置 → 账号 → 开启「CardDAV/CalDAV 服务」→ 生成授权码。
2. **Google 私密地址**：网页版 Google 日历 → 左侧「课程」⋮ → 设置和共享 → 集成日历 → 复制「iCal 格式的私密地址」。
3. 在本目录打开终端，录入凭据（输入不回显）：
   ```
   .\Sync.cmd setup
   ```
4. 只读检查（不写入 QQ），确认能拉到 Google、能看到 QQ 的日历列表：
   ```
   .\Sync.cmd check
   ```
   想同步到 QQ 的某个指定日历，把它的名字填进 `config.json` 的 `qq_calendar`；留空就用列表里第一个。
5. 正式同步一次：
   ```
   .\Sync.cmd sync
   ```
6. 手机端：装 DAVx⁵（F-Droid 免费），添加账号 → 用 URL 和用户名登录 → URL `https://dav.qq.com`，用户名为 QQ 邮箱，密码为授权码；勾选日历。vivo 设置里允许 DAVx⁵ 自启动、后台高耗电，并在最近任务里锁定它。
7. 确认手机上看到课程后，注册定时任务（每 30 分钟，登录后运行，无窗口）：
   ```
   pwsh -File .\Install-Task.ps1
   ```

## 日常

- 我在 Google「课程」日历里改日程，最多大约半小时（脚本间隔 + DAVx⁵ 同步间隔）后到手机上。
- 电脑关机或代理没开时这段时间不同步，恢复后自动补上。
- 日志：`logs\sync.log`。授权码失效（改了 QQ 密码等）时会出现「认证失败」，重新 `setup` 即可。
- Google 访问走系统代理；需要指定代理时填 `config.json` 的 `google_proxy`，如 `http://127.0.0.1:7890`。
- Python 默认用 Codex 附带的 3.12；它的路径随 Codex 升级变了的话，设置环境变量 `CALSYNC_PYTHON` 指向新的 `python.exe`，并重跑 `Install-Task.ps1`。

## 测试

```
python -m unittest discover -s tests -v
```

测试用本地模拟的 CalDAV 服务器跑完整流程，不碰真实账号。还没有对真实的 dav.qq.com 测过。
