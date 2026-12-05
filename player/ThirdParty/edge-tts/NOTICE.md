# Edge 在线语音签名实现

`Services/EdgeGec.cs` 的 GEC v2 算法移植自 rany2/edge-tts 的 `drm.py`。此文件按 GNU LGPL 第三版授权；此说明不改变项目其他文件的许可。

- 上游项目：https://github.com/rany2/edge-tts
- 上游修订：`1442a4b3ce5c1703789c7570588064126059343d`
- 原始文件：https://github.com/rany2/edge-tts/blob/1442a4b3ce5c1703789c7570588064126059343d/src/edge_tts/drm.py
- 上游许可：https://github.com/rany2/edge-tts/blob/1442a4b3ce5c1703789c7570588064126059343d/LICENSE

修改说明（2026-12-05）：将 Python 签名算法移植为 C#，使用 .NET 的字节序读写和整数运算；通过固定时间向量与上游实现对照验证。

本目录的 `LICENSE` 保留上游完整许可文件，`COPYING` 保留其引用的 GNU GPL 第三版正文。上游仅 `srt.py` 使用 MIT 许可；本项目移植的是 LGPLv3 的签名实现，不能将其视为 MIT 代码。

发布包的 `source/player/` 提供播放器的构建源码，包括该签名实现和所需资源，不包含本机配置。修改签名代码后，可使用支持 .NET 8 Windows 目标的 SDK，在该目录重新构建：

```powershell
dotnet publish Player.csproj -c Release -r win-x64 --self-contained true -p:IncludeNativeLibrariesForSelfExtract=true -o ../../rebuilt-player
```

构建会从 NuGet 恢复项目声明的依赖。分发时请保留本目录的许可、说明及对应源码。
