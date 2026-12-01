# MRPet Unity 动画预览

在 Unity 2022.3 中打开工程和 `Assets/PetPreview.unity`，点击 Play。按 Tab 或点击 `Switch pet` 切换角色。按空格或点击 `Wave` 播放当前形象的挥手动作。

在编辑器菜单选择 `MRPet → Build Windows Preview` 可生成 `Build/MRPet.exe`。

素材已经随工程导入。需要重新生成时，用已安装 Pillow 的 Python 执行 `python Tools/import_pet_atlases.py "大肥鱼桌宠模型.zip"`。脚本读取 `Tools/mrpet-action-labels.json` 中的动作标签，结合素材的默认动作、触摸区域和待机间隔生成 `ActionLibrary.json`。

带原生音轨的素材包需要 PATH 上的 FFmpeg，也可以用 `--ffmpeg` 指定路径。只更新现有动画的音轨时，执行 `python Tools/import_pet_atlases.py "大肥鱼桌宠模型.zip" --audio-only`。脚本按角色和动作 ID 匹配音轨，并按图集的裁剪和抽帧规则转成 OGG。可在动作绑定中设置 `volume`（0 为静音，省略时为 1）。

桌宠连续待机后，从当前形象已绑定的非移动动作里抽一个播放。默认呼吸动画用作基础待机，走路和踏步用于自动走动和摇杆移动。每个形象的同一随机动作冷却 90 秒，连续两次也会避开重复和互斥组合。触摸、抓起和移动可打断正在播放的随机动作。

## Quest 3 交互动画

Unity 2022.3.22f1 需安装 Android Build Support、SDK 32、NDK r23b 和 OpenJDK 11。选择 `MRPet → Build Quest Preview APK` 生成 `Build/MRPet-Quest-M6.apk`。这是 ARM64、Vulkan、Multiview 的侧载测试包。

进入头显应用后允许空间数据访问。视野前方约 1.35 米处会出现桌宠。看向桌面并按右手柄扳机，当前控制的桌宠会落到视线命中的平面上。桌宠待机时约 18 厘米高，脚底根据素材透明边界对齐。

先把桌宠放到伸手可及的桌面，再放下手柄并切换到手部追踪。用拇指和食指夹住头顶发区，捏合后即可提起。松手时看向落点，桌宠会落到下方约 60 厘米内检测到的近水平表面。没有命中时，桌宠落到头显的追踪地面。

角色脚下的软阴影贴在最近的支撑面上。角色悬空时，阴影会随着高度变宽变淡，离地约 60 厘米时完全隐去。

桌宠在确认有支撑的表面上安静一段时间后，会在落点附近走一小段。它用环境深度或房间锚点检查脚下和前方，在桌沿、障碍或无法确认的区域前尝试转向。触摸、抓放、摇杆和语音互动优先。

| 交互 | 动画 |
| --- | --- |
| 捏住头发提起 | 循环播放素材中的「被鼠标拖拽悬空反馈」，沿头发位置对齐悬空帧 |
| 松手并落地 | 空中保持悬空动作，着地后短暂压缩回弹并回到待机 |
| 伸出食指轻触头部 | 「点击回应-害羞惊讶」 |
| 轻点身体或持续接触约 0.55 秒 | 分别播放「开心跃动」和「挠痒咯咯笑」 |
| 约 3 秒内分开轻触 3 次 | 「点击回应-傲娇生气」 |
| 手在头旁停约 3 秒 | 「东张西望」 |
| 手快速掠近、尚未接触 | 「被吓一跳」 |
| 人走近或按 B | 「点击回应-元气挥手」 |
| 右摇杆左右或前后移动桌宠 | 左右播放形象的默认移动动作，前后播放「原地漂浮踏步」 |

头部和身体的区域来自素材包的 manifest。轻触需要食指短暂停在区域内。一次接触只计一次，离开后才记下一次。捏合抓放期间，悬空动画优先播放。

| 手柄操作 | 功能 |
| --- | --- |
| A | 将看向的角色重置到视线前方 |
| B | 让看向的角色挥手一次 |
| 右手柄扳机 | 把视线附近的角色放到命中的近水平表面 |
| 左摇杆上下 | 调整高度 |
| 右摇杆 | 前后、左右移动 |
| X | 场景里只有一个角色时，原地切换它的形象 |
| Y | 开关新版软遮挡 |
| 按下左摇杆 | 打开角色和语音菜单 |
| 按住左扳机 | 用 Quest 麦克风说话，松手后发送 |

验收时先捏头发提起再松手，检查悬空动作、落地和脚底位置。再分别试轻触头部、按住身体、三次分开轻触和摇杆移动。`adb logcat -s Unity` 中的 `MRPet Quest` 日志会显示抓起、落点、落地和触摸反应。

待机验收时保持桌宠静止，用 `idle variant` 日志核对动作开始、完整播放和交互打断。

验收原生音效时，添加 Qwen，长按身体触发挠痒，或等待「悠闲哼歌」随机播放。音效随角色位置播放，切换动作时旧音效约 50 毫秒淡出。蓝毛小女仆、GPT 和蓝毛·新动作包的当前动作没有匹配的原音轨，可用来验证静音动作。

有原音轨的默认呼吸待机动作会随画面循环播放音轨。Qwen 的默认呼吸待机是静音的，它的「悠闲哼歌」是独立的带声动作。

## 角色与语音

按下左摇杆打开菜单。用右手柄指向角色卡片并按右扳机，可添加素材库里的 9 个形象。点「场景管理」可以按编号删除单个角色，或点「设为控制」选定摇杆和下一次语音的目标。删除当前控制角色时自动选中仍在场景里的角色，场景也可以全部清空再添加。

触摸、长按和捏头发直接作用在手指接触到的角色上。蓝毛新动作包缺少悬空动画，提起时保持待机姿势。

在「语音设置」中录入 DeepSeek API Key 并测试连接。Key 由 Quest 的 Android Keystore 加密保存。首次使用麦克风时在头显内授权；「测试麦克风」只检查本机是否录到了声音。对话时按住左扳机说话，松手会将最长 12 秒的录音发送给 DeepSeek 转写，随后由对话模型从当前角色的动作白名单选动作。转写和回复显示在视野下方。

已配置 DeepSeek 后，捏起、落地、轻触、长按、连戳和走近都可以触发角色头顶的气泡。触摸确认后立即发出请求，持续触碰达到长按阈值时会升级为挠痒反应。互动用 Flash 生成一句短台词，气泡会过滤括号旁白。可用 `adb logcat -s Unity` 查看互动和字幕耗时。

头显保持跟踪且连续 3 分钟没有触摸、移动或语音互动时，当前角色会主动搭一次话，间隔至少 7 分钟。未配置 Key 时会播放伸懒腰等本地动作。角色可以在回复中参考支撑面高度、与用户的距离和相对朝向。系统提供房间模型时，角色还能参考 MRUK 识别出的桌面、沙发、床或墙面。房间模型不可用时，应用会根据深度采样判断水平支撑面。

## Quest USB 测试

在 Unity 菜单选择 `MRPet → Build Quest ADB Test APK`，生成 `Build/MRPet-Quest-M6-Test.apk`。它使用与正式包相同的应用标识和加密设置。测试命令仅供已授权的 Android 调试 shell 调用。

```powershell
adb shell content call --uri content://com.mrpet.quest.test --method status
adb shell content call --uri content://com.mrpet.quest.test --method avatar --arg qwen
adb shell content call --uri content://com.mrpet.quest.test --method ask --arg room
adb shell content call --uri content://com.mrpet.quest.test --method result --arg REQUEST_ID
```

提交命令会返回请求 ID。将 `REQUEST_ID` 替换为返回的数字即可查询执行结果。连接了多台设备时，在 `adb` 后加 `-s <Quest 序列号>`。状态里的 `keyConfigured` 只表示是否已保存 Key。

| 命令 | 参数和用途 |
| --- | --- |
| `status` | 查看角色、动作、音频、场景、HUD 和语音状态 |
| `avatar` | 角色 ID，例如 `qwen`、`glm`，选中已有角色或添加角色 |
| `play` | 动作名称，例如 `Idle`、`IdleHum`、`BodyTicklish` |
| `walk` | 立即尝试在实测表面上走一段。参数 `place` 会探测当前角色下方并把它放到测得的支撑面上 |
| `hud` / `close-menu` | 显示本地测试字幕或关闭设置菜单 |
| `connect` | 用应用内已保存的 Key 检查所选模型 |
| `ask` | 使用预置问句 `greet`、`room`、`wave`、`dance` |
| `event` | 例如 `LiftedByHair`、`Landed`、`RapidPoked`，模拟动作并走物理反馈请求 |
| `idle` | 模拟已经空闲 3 分钟，使用正常冷却和主动搭话流程 |
| `asr` | 将 16 kHz 单声道 WAV 推送到 `/sdcard/Android/data/com.mrpet.quest/files/mrpet-test.wav`，然后执行此命令 |

## 素材署名

项目中的角色图集和动作音轨由上游精灵图重新排布、裁剪、抽帧和转码而来。大肥鱼的原型「溟月」由上善无形创作，DeepSeek 女仆鲸鱼娘由 ZipZipPipe 二创。角色素材遵循上游的 [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/) 及各自来源条款。Noto Sans CJK 字体的许可随字体保存在 `Assets/Resources/Voice/OFL.txt`。

动画和原音轨来自 aboutme-pets，本版音轨对应提交 `df864c0`。蓝毛小女仆的原始素材来自 dsh-pet，其他角色包的基础立绘来自 crosspet。素材使用和署名遵循各素材包说明。中文界面使用 Noto Sans CJK。 [素材版本](https://github.com/hunmer/aboutme-pets/tree/df864c0c7db75857854740b301f6677e50d0b29c) · [dsh-pet](https://github.com/PC2005-cloud/dsh-pet) · [crosspet](https://github.com/lokicorvus/crosspet) · [Noto Sans CJK](https://github.com/notofonts/noto-cjk/blob/main/Sans/LICENSE)
