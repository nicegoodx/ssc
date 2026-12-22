# 随手传 2 构建

Windows 端在 v2，安卓端在 mobile，共用的 WebRTC 逻辑与自动配对依赖在 peer。目录的相对位置需保持不变。

## Windows

在 Windows x64 安装 .NET 9 SDK。用 PowerShell 在源码根目录运行以下命令。首次还原依赖需要连接 NuGet。

    dotnet publish .\v2\Nearby.csproj -c Release -o .\win
    .\win\随手传2.exe

生成自包含单文件程序，跨网模式另需系统 WebView2 运行时。Windows 版使用 QRCoder、Microsoft.Web.WebView2 和 Windows SDK。

## Android

使用 JDK 17，将 JAVA_HOME 指向 JDK 目录。在 Android SDK 中准备 Platform 35 与 Build Tools 35.0.0，设置 ANDROID_HOME 后在 PowerShell 7 中运行以下命令。

    .\mobile\build.ps1 -SdkRoot $env:ANDROID_HOME

脚本从 Maven Central 获取 ZXing Core 3.5.3，生成并校验 apk-build\direct.apk。首次构建会在本地 apk-build 目录生成签名密钥和随机密码文件。不要分享、提交此目录中的密钥或密码。用另一把密钥构建的 APK 不能直接覆盖已有安装。

## 依赖许可

- QRCoder 1.9.0，许可见 v2/LICENSE.txt。
- MQTT.js 5.14.1，许可见 peer/MQTT-LICENSE.md。
- ZXing Core 3.5.3，许可见 mobile/ZXing-LICENSE.txt。
- 微软组件的许可随 SDK 和对应的 NuGet 包提供。
