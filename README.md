# ScreenMirrorHelper

给 Wallpaper Engine 壁纸《女孩电脑旁-竖直副屏屏幕联动》用的主屏镜像小工具。

壁纸放在竖屏副屏上，画面里的显示器有一块透明区域，需要显示主屏的实时画面。这个程序负责抓取主屏、压成 MJPEG，然后通过本机 `127.0.0.1` 提供给壁纸。它只是壁纸的附属软件，不是 Wallpaper Engine 官方组件，也不包含壁纸本体。

## 用法

1. 到 Releases 下载 zip，解压到任意目录。
2. 双击 `启动镜像助手.cmd`。程序在后台运行，没有窗口和托盘图标。
3. 壁纸属性里的「主屏镜像助手地址」保持默认 `http://127.0.0.1:18765`。启动后几秒内壁纸会自动连上；没连上就在壁纸属性里勾选一次「⟳ 重载主屏镜像」。
4. 不想用时运行 `停止镜像助手.cmd`，或者访问 `http://127.0.0.1:18765/stop`。

也可以自己把 `ScreenMirrorHelper.exe` 的快捷方式放进 `shell:startup`，让它登录后启动。程序本身不写启动项，也不改注册表。

## 配置

同目录的 `config.ini`，改完重启程序生效：

```ini
port=18765
fps=15
width=960
height=540
quality=80
```

- `port`：本地监听端口，默认 `18765`
- `fps`：抓屏帧率，范围 1–60
- `width` / `height`：输出尺寸，默认 960×540；高度会按主屏比例自动修正
- `quality`：JPEG 质量，范围 30–100

## 自己编译

Windows 10/11 自带 .NET Framework 4.x，不需要装 SDK。双击 `build.cmd` 就会调用系统里的 `csc.exe` 重新编译 `ScreenMirrorHelper.cs`，生成 `ScreenMirrorHelper.exe`。

## 本地接口

服务只监听 `127.0.0.1`，默认没有鉴权，不要把端口映射到公网。

- `GET /status`：运行状态 JSON
- `GET /frame.jpg`：当前帧 JPEG
- `GET /stream.mjpg`：MJPEG 流
- `GET /stop`：退出程序

## 小说明

- 只抓 Windows 设置的「主显示器」。
- 用 GDI 截图，适合副屏壁纸这种小尺寸画面；没做复杂优化。
- 不联网、不上传画面，所有数据都在本机回环地址里。
- 仓库里放了源码和编译好的 exe。不放心可以直接看代码，或者自己跑 `build.cmd`。
