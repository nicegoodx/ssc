# ssc · 随手传

在 Windows 电脑和安卓手机之间双向传文件。电脑端可拖入文件，手机端可多选发送。无需自建文件中转服务器。

## 下载 2.0

- [Windows x64 免安装版](https://github.com/nicegoodx/ssc/raw/refs/heads/main/dist/随手传2.exe) 适用于 Windows 10 2004 及以上版本。跨网直传需要 Edge WebView2。
- [安卓安装包](https://github.com/nicegoodx/ssc/raw/refs/heads/main/dist/随手传2-安卓.apk) 适用于 Android 10 及以上版本，仅在跨网直传时需要安装。

## 选择连接方式

| 场景 | 电脑端 | 手机端 |
| --- | --- | --- |
| 两端的网络互通 | 选择「局域网」 | 用系统相机扫码，在浏览器收发文件 |
| 台式机接网线，手机使用 5G | 选择「跨网直传」，可勾选「自动配对」 | 用安卓客户端扫码，手动配对时将回码贴回电脑 |
| 笔记本在手边，附近没有路由器 | 选择「Wi-Fi Direct」，需要兼容的无线网卡 | 用系统相机扫第一个码加入 Wi-Fi，再扫第二个码打开传输页 |

局域网模式使用 HTTP，仅在可信网络使用。跨网模式使用 Cloudflare STUN 探测地址，自动配对时通过 EMQX 公共服务交换加密回码。文件通过 WebRTC 数据通道加密直传。没有配置 TURN 中转，网络限制可能导致直连失败。

传输时保持两端打开。请勿公开二维码或邀请文本。更多步骤和故障排查见[使用说明](使用说明.md)。

## 源码和构建

| 目录 | 内容 |
| --- | --- |
| [v2](v2/) | Windows 客户端，使用 C#、WPF 和 WebView2 |
| [mobile](mobile/) | 安卓客户端、扫码与本地文件保存 |
| [peer](peer/) | 两端共用的 WebRTC 传输和配对逻辑 |
| [dist](dist/) | 可直接使用的 Windows 程序和安卓安装包 |
| [legacy](legacy/) | 1.0 局域网版源码和 Windows 程序，运行需要 .NET 9 桌面及 ASP.NET Core 运行时 |

从源码构建请查看[构建说明](BUILD.md)。仓库不包含安卓签名私钥。自行构建生成的 APK 使用新密钥，不能直接覆盖安装仓库中提供的版本。
