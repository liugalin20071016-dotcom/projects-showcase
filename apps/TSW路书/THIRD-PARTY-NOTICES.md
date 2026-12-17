# 第三方组件声明 / Third-party notices

TSW 路书本身以 GPL-3.0-or-later 发布（见 `LICENSE`）。程序用到或随程序分发的第三方组件如下，它们各自的许可证都与 GPL-3.0 兼容。

| 组件 | 用途 | 许可证 |
|---|---|---|
| .NET 10 运行时 / Windows Forms | 程序运行环境（不随程序分发，需系统已安装） | MIT |
| Microsoft.Web.WebView2（SDK 1.0.4370.26：`Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll`、`WebView2Loader.dll`） | 网页显示，打包在 exe 里 | BSD-3-Clause（见下） |
| Microsoft Edge WebView2 运行时 | 网页显示（系统组件，不随程序分发） | Microsoft 软件许可条款 |

字体（Cascadia Mono、思源黑体 Source Han Sans、Bahnschrift 等）都使用系统里已安装的，不随程序分发。

## Microsoft.Web.WebView2 SDK

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors 
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

微软在 NuGet 包里附带的 NOTICE.txt 说明：WebView2 SDK 含第三方开源代码，源码可在 https://3rdpartysource.microsoft.com 获取。
