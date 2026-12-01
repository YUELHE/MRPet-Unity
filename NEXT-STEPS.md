# MRPet Quest · 下一步演进任务说明书（v0.12 / M5.5~M6）

> **致接手开发的 AI（ChatGPT / 开发者）**：
>
> 当前工程（Unity 2022.3 LTS）已完成 **M0 至 M5.2** 的高水平交付：
> - Passthrough 透视 + 环境软遮挡（自定义 BiRP 深度着色器，含脚底 Bias）；
> - 头发区物理接触抓取（OVRHand 双指捏合检测、悬吊物理、落地吸附）；
> - 细腻触摸互动（摸头、戳身体、挠痒、速度掠过惊吓、靠近挥手）；
> - 动画状态机（闲置加权随机、90秒冷却、标签互斥、打断优先级）；
> - 9 个角色预制库与 VR 悬浮控制面板；
> - DeepSeek 语音输入（16kHz WAV + VAD）与结构化动作决策（KeyStore 硬件加密存储）。
>
> ---
>
> ### 用户核心决策与需求变更（请严格遵守）
> 1. **暂不接入复杂 TTS（文本转语音）**：回复内容**继续保留在视野下方 HUD 字幕显示**即可。
> 2. **动作原生音效播放（Action Native Audio）**：原素材包中自带的音效（如哼歌、笑声、碎碎念），在动作起播时同步播放；没有音效的动作保持纯字幕与纯画面，不强求 TTS。
> 3. **核心任务目标**：将桌宠从“被动的指令响应工具”转变为**“有知觉、有脾气、能感知现实环境”的陪伴角色**。
>
> ---

## 任务拆解与实施指南

---

### 任务 1：动作原生音效播放系统（Action Native Audio）

#### 1.1 背景与现状
原素材包（`raw/` 与 `manifest.json`）中，部分动作（如 `IdleHum` 悠闲哼歌、`BodyTicklish` 挠痒咯咯笑、`Startled` 被吓一跳等）配有自带的 `audio/*.m4a` 或 wav 音频片段。目前工程在 Unity 中仅播放了视觉序列帧，没有声音流出。

#### 1.2 具体实现要求
1. **音频资产导入与绑定**：
   - 检查 `Tools/import_pet_atlases.py` 与 `Assets/Resources/PetAnimations/`，将动作对应的音频剪辑（AudioClip）导入为 Unity 支持格式（WAV / OGG / MP3）。
   - 在 `ActionLibrary.json` 的 `ClipBinding` 中增加 `audio` 字段（指向 `Resources` 下的音频资源路径或 AudioClip 名称）。
2. **`PetPreview.cs` 增加音频驱动**：
   - 在 `PetPreview` 对象上动态挂载或获取 `AudioSource`（设置 `playOnAwake = false`, `spatialBlend = 1.0f` 开启 3D 音效，跟随小人位置）。
   - 在 `PlayClip(Action action)` 时：
     - 若当前动作有绑定音频，触发 `audioSource.clip = ...; audioSource.Play();`。
     - 切换动作或被交互打断时，停止上一动作音效播放（`audioSource.Stop()`），淡出过渡 0.05 秒。
3. **音量归一化**：
   - 不同角色的音效增益可能不一致，在 `ClipBinding` 中提供可选的 `volume = 1.0f` 参数，防止某些动作声音过响或过轻。

---

### 任务 2：物理交互事件流 $\rightarrow$ AI 反应闭环（赋予角色灵魂）

#### 2.1 背景与现状
目前用手捏头发提起、轻抚头部、连续拍戳身体等，只在本地触发了单纯的骨骼序列帧切换，**AI 角色本身完全不知道自己正被抓或被摸**，缺少语言反馈。

#### 2.2 具体实现要求
1. **交互事件分发接口**：
   - 在 `QuestVoiceSession.cs` 中提供事件接收接口：
     ```csharp
     internal enum PetPhysicalEvent { LiftedByHair, Landed, HeadPatted, BodyPoked, RapidPoked, Approached }
     internal void NotifyPhysicalEvent(PetPreview character, PetPhysicalEvent evt);
     ```
2. **事件源挂钩**：
   - 在 `QuestHandGrab.cs` 的 `TryGrab` 成功抓起瞬间，分发 `LiftedByHair`；
   - 在 `Fall()` 落地瞬间分发 `Landed`；
   - 在 `QuestTouchReactions.cs` 判定到长按（`Hold`）或连续轻敲 3 次（`taps >= 3`）时，分别分发对应事件。
3. **事件防抖与冷却（Rate-Limiting）**：
   - 避免每摸一下就调用一次 DeepSeek API（不仅浪费 Token 还会造成请求堆积）。
   - 设定事件冷却机制：同类物理事件至少间隔 **8~12 秒**才允许向 DeepSeek 发送一次请求；
   - 正在录音或正在请求中时不插入新事件。
4. **注入 System Prompt 与事件指令**：
   - 当事件触发且通过冷却时，构建带有情境的 Prompt：
     ```json
     {
       "role": "user",
       "content": "[情境反馈：用户用手捏住你的头发把你拎到了半空中，你在空中双脚乱晃]"
     }
     ```
   - DeepSeek 收到后返回符合情景的短台词并在 HUD 出现（例如：“哇啊！好高好高！头发要被扯掉啦，快放我下来！QAQ”）。
5. **升级 System Prompt 人设（[DeepSeekVoiceClient.cs](file:///c:/1MR/MRPet-Unity/Assets/Quest/DeepSeekVoiceClient.cs)）**：
   - 替换当前简陋的客服式提示词，为不同角色注入鲜明二次元人设（蓝毛小女仆、傲娇、元气），输出要求简短、生动、带有情绪与心理短括号（如 `(被揪住头发拼命挣扎)`）。

---

### 任务 3：主动搭话机制（Proactive Idle Speech）

#### 3.1 背景与现状
用户戴着 Quest 沉浸在房间中时，若长时间未与小人说话或交互，小人会一直纯循环闲置动作，缺乏“住在这个房间里的生命感”。

#### 3.2 具体实现要求
1. **空闲计时器**：
   - 在 `QuestVoiceSession.cs` 中增加 `lastInteractionTime`；
   - 当用户连续 **180 ~ 300 秒（3~5分钟）**没有任何触摸、移动、语音互动时，判定进入“冷落状态”。
2. **触发主动吐槽**：
   - 自动向 DeepSeek 发起轻量 Prompt：
     `[情境反馈：用户已经发呆或专注做别的事情好几分钟没理你了，你有些无聊]`
   - 得到回复后显示在 HUD 上，同时驱动一个思考或伸懒腰动作（如：“喂——你在发呆还是在忙呀？我都快睡着啦……”）。
   - 触发一次后进入长达 5~10 分钟的冷却期，绝不刷屏打扰用户。

---

### 任务 4：贴地柔和阴影（Foot Shadow，消除浮空感）

#### 4.1 背景与现状
当前 Shader 完美解决了纸片人贴合真实桌面时的深度穿帮（断脚问题），但由于 2D Quad 缺乏自阴影，视觉上依然略像一张“悬浮贴纸”。

#### 4.2 具体实现要求
1. **阴影面片设计**：
   - 在每个角色的根节点下动态实例化一个平行于地面（XZ 平面）的圆形/椭圆面片 `FootShadow`。
   - 使用一张边缘羽化（Gaussian Blur）的透明黑色椭圆贴图，材质使用简单的 Unlit Alpha Blended 模式（关闭 ZWrite，Cull Off）。
2. **随高度动态投影变换**：
   - 在 `PetPreview.cs` 的 LateUpdate 或地面同步逻辑中：
     - 获取脚底相对于桌面的高度差：$\Delta y = \text{pet.position.y} - \text{surfaceHeight}$；
     - 投影面片固定贴合在真实表面上方 1~2mm 处（防止 Z-Fighting）：$\text{shadow.position.y} = \text{surfaceHeight} + 0.002f$；
     - **阴影大小与不透明度衰减**：
       - 当小人站在桌面上（$\Delta y \approx 0$）：Alpha 为 0.65，缩放比例为 $1.0\times$；
       - 当小人被手捏起悬空（$\Delta y$ 从 0 增至 0.6m）：Alpha 平滑线性衰减至 0，尺寸放大至 $1.4\times$。
   - **体感提升**：手捏提起时，看着地面的影子变大变淡；放下时看着影子收聚变实，物理落地感瞬间建立。

---

### 任务 5：房间环境感知 L1（MRUK 房间布局注入 Prompt）

#### 5.1 背景与现状
Quest 3 会扫描房间的边界与平面（桌子、墙壁、沙发等）。目前工程只用了 `EnvironmentRaycast` 找落点，未将房间的整体布局信息传递给 AI。

#### 5.2 具体实现要求
1. **场景描述生成器**（在 `QuestOcclusionPreview.cs` 中扩展）：
   - 查询当前环境深度与锚点信息（或在场景开始时收集视线前方的表面特征）：
     - 当前所在平面高度（如：高 0.72 米的桌面）；
     - 距离头显使用者的真实距离（如：距你 0.65 米）；
     - 头部朝向与大致空间。
2. **结构化注入**：
   - 格式化为一小段简洁中文塞入 `DeepSeekVoiceClient.cs` 的 System Context：
     `【所处物理环境】：你现在站在一张高约 0.75m 的桌面上，距离主人约 0.6 米。`
   - 当用户询问“你在哪呢”、“你看我房间怎么样”时，AI 能够自然引用这一空间信息做出拟真回应。

---

## 阶段验收清单（Checklist）

完成以上任务后，在 Quest 3 真机上验证以下场景：

- [ ] **动作自带音效**：播放哼歌、笑声动作时，头显能听到对应声音；没有音效的动作正常静音播放。
- [ ] **被捏反应闭环**：伸手捏住头发提起，不仅播放悬空挣扎动作，HUD 会弹出小人求饶/抗议的台词。
- [ ] **连摸反应闭环**：快速戳 3 次小人身体，小人做生气动作，且随后抱怨“别乱戳啦”。
- [ ] **贴地阴影**：站在桌上脚下有一圈柔和黑色小阴影；手拎起来时，影子随着高度平滑变淡消失；放下时影子恢复。
- [ ] **主动自言自语**：把头显放在一旁不操作 3 分钟，小人会主动伸懒腰并弹出无聊吐槽的台词。
