# 安全说明（Security）

## 数据流与攻击面

| 环节 | 做法 |
| --- | --- |
| 密码保存 | Windows DPAPI（CurrentUser）加密，配置文件中只存密文 |
| ONVIF | 手写 SOAP 1.2 + WS-Security `UsernameToken`，口令摘要使用 SHA-1 `PasswordDigest`（ONVIF 规范要求） |
| HTTPS（ONVIF/ISAPI） | 首次连接记录服务器证书 SHA-256 指纹（TOFU），之后指纹不一致即拒绝，防中间人；不会静默忽略证书错误 |
| ISAPI | HTTP Digest 认证 |
| 大华 CGI | HTTP Digest 认证（`magicBox.cgi` / `configManager.cgi`） |
| 网段扫描 | 仅探测用户填写的 IP 范围（最多 2048 个地址），只做 TCP 连接与只读的 ONVIF/ISAPI/大华/RTSP 指纹请求；扫描用凭据不落盘 |
| RTSP | 凭据 URL 编码后随地址发送；只在内存与 ffmpeg 子进程命令行中短暂出现，不写入配置文件 |
| 子进程 | FFmpeg/ffprobe 以参数列表（非 shell 字符串）启动，录像目录来自受控的 `RecordFolder`（已过滤非法字符与保留设备名） |
| 局域网发现 | WS-Discovery 标准组播，只读不写 |
| 文件写入 | `config.json` 先写临时文件再原子替换 |
| 崩溃信息 | 仅写入本地 `crash.log`，不上传 |
| 软件更新 | 只从清单中的 HTTPS 地址下载更新包，先校验清单给出的 SHA-256 再解压；解压校验路径（阻止 zip-slip）；更新助手由参数文件驱动，不使用 shell 拼接，不删除用户数据目录 |

## 已知注意点

- RTSP 地址中的密码会出现在本机 ffmpeg 进程的命令行中（操作系统层面同用户可见），这是 FFmpeg 拉流的固有限制。
- `config.json` 用 DPAPI 保护密码，但设备地址、用户名、目录路径是明文——请妥善保管配置文件。
- 录像/抓拍/导出文件是摄像头原始内容，权限由所在目录决定。
- FFmpeg 为外部依赖，不在本仓库内；请从可信来源下载。

## 报告漏洞

请通过 GitHub 仓库的 **Security → Report a vulnerability / Issues** 私下或公开报告，并附上复现步骤与版本号。
在修复发布前请勿公开细节。
