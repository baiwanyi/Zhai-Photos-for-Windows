/*
 * 局域网 Web 页面脚本。
 * 职责：登录、图片流与视频流两个视图的分页拉取与渲染、收藏分组筛选、全屏播放器的上下翻页播放（顶栏常驻、控件贴底、加载提示）。
 * 复用约定：所有请求经 fetchJson 统一处理 401（弹登录）与非 2xx；图标一律走 /icons.svg 的 sprite，
 *          以 createElementNS 构造 svg/use，不拼 HTML 字符串；显隐判断走 isShown，
 *          空态显隐走 showEmpty / syncEmptyWithGrid。
 * 关键约束：用户数据（文件名）只能以 textContent 写入，禁止 innerHTML；
 *          两个视图各自从 offset=0 独立分页，切换即重取，不共享游标；
 *          图片磁贴不可交互；视频磁贴点击进入全屏播放器，翻页靠 scroll-snap，
 *          播放/暂停由 IntersectionObserver 按可见比例控制（避免多条同时出声）；
 *          列表重置会递增 feedGeneration，在途请求回来发现代次不符必须丢弃结果。
 */
(function () {
    "use strict";

    const SVG_NS = "http://www.w3.org/2000/svg";

    const PAGE_SIZE = 20;

    // 距底部不足这个距离就预取下一页：留出一屏的余量，滚到底时新磁贴已就位。
    const NEAR_BOTTOM_GAP = 400;

    // 原生控制栏高度：控件展开时，落在这一条内的点击属于进度条/音量条，不能用来收起控件。
    const CONTROL_BAR_HEIGHT = 56;

    // 空态标题与说明两段式；图片流与视频共用这一组通用提示，切视图、关播放器都复位成它。
    const EMPTY_IMAGE_TITLE = "还没有收藏的内容";
    const EMPTY_IMAGE_TEXT = "在桌面端收藏照片/视频后会出现在这里。";

    const header = document.getElementById("header");
    const grid = document.getElementById("grid");
    const loading = document.getElementById("loading");
    const empty = document.getElementById("empty");
    // 空态里的品牌图标常驻，因此标题与说明只能分别写到这两个子节点，不能覆盖 #empty 的 textContent。
    const emptyTitle = document.getElementById("emptyTitle");
    const emptyText = document.getElementById("emptyText");
    const loginOverlay = document.getElementById("loginOverlay");
    const loginForm = document.getElementById("loginForm");
    const passwordBox = document.getElementById("passwordBox");
    const loginError = document.getElementById("loginError");
    const imageTab = document.getElementById("imageTab");
    const videoTab = document.getElementById("videoTab");
    const sortButton = document.getElementById("sortButton");
    const sortIcon = sortButton.querySelector("use");
    const groupSelect = document.getElementById("groupSelect");
    const clearGroupButton = document.getElementById("clearGroupButton");
    const player = document.getElementById("player");
    const playerTrack = document.getElementById("playerTrack");
    const photo = document.getElementById("photo");
    const photoImage = document.getElementById("photoImage");

    let offset = 0;
    let hasMore = true;
    let loadingPage = false;

    // 列表代次：resetAndLoad 递增。滚动中切换排序/重新登录时，旧请求会晚于清空返回，
    // 若直接 append 会把上一份排序的数据混进新列表，所以按代次丢弃。
    let feedGeneration = 0;

    // 随机序是环形浏览：从随机起点加载到 rank 末尾，再回绕取 [0, 起点) 补齐全库。
    // randomStart 固定为本次随机起点（回绕上界），randomWrapped 标记是否进入第二段。
    let randomStart = null;
    let randomWrapped = false;

    // 网格只承载图片流；视频没有列表页——点「视频」直接进全屏播放器，翻页数据单独拉取。
    let videoItems = [];
    let slideObserver = null;
    let openingVideos = false;

    // 排序模式：recent = 修改时间倒序；random = 随机序（每次重载换起点，同一次浏览内翻页稳定）。
    // 选择写进 localStorage，刷新页面后保持。
    let sortMode = readSortMode();
    let randomCursor = null;

    // 分组筛选：空串 = 全部分组，"0" = 未分组，其余为分组主键；与 /api/items 的 group 参数同语义。
    let groupFilter = "";

    // 顶栏是否处于滚动态（已换成磨砂背景），只在真正翻转时才改类名。
    let headerStuck = false;

    /** 读取上次选择的排序模式；隐私模式下 localStorage 可能抛错，退回顺序。 */
    function readSortMode() {
        try {
            return localStorage.getItem("zhaiphotos.sort") === "random" ? "random" : "recent";
        } catch (error) {
            return "recent";
        }
    }

    /** 随机起点：取值域与 Schema v4 的 random_rank 一致（[0, 2147483647)）。 */
    function newRandomCursor() {
        return Math.floor(Math.random() * 2147483647);
    }

    /** 显隐统一以 .hidden 为唯一真源，避免再从计算样式推断显示状态。 */
    function isShown(element) {
        return !element.classList.contains("hidden");
    }

    /** 展示空态：分别写标题与说明，保留常驻的品牌图标与两段式版式。 */
    function showEmpty(title, message) {
        emptyTitle.textContent = title;
        emptyText.textContent = message;
        empty.classList.remove("hidden");
    }

    /** 按网格里是否已有磁贴决定空态显隐；视频空态时图片流被隐藏，不参与此判断。
     *  随机排序下 offset 恒为 0，也不能用 offset 判断。 */
    function syncEmptyWithGrid() {
        if (grid.classList.contains("hidden")) { return; }
        empty.classList.toggle("hidden", grid.children.length > 0);
    }

    // 图标取自 sprite：use 引用 /icons.svg 中的 symbol，颜色随 currentColor 继承。
    function icon(name, className) {
        const svg = document.createElementNS(SVG_NS, "svg");
        svg.setAttribute("class", className);
        svg.setAttribute("aria-hidden", "true");

        const use = document.createElementNS(SVG_NS, "use");
        use.setAttribute("href", "/icons.svg#i-" + name);
        svg.appendChild(use);

        return svg;
    }

    async function fetchJson(url, options) {
        const response = await fetch(url, options);
        if (response.status === 401) {
            showLogin();
            throw new Error("unauthorized");
        }
        if (!response.ok) {
            throw new Error("http " + response.status);
        }
        return response.json();
    }

    function showLogin() {
        loginOverlay.classList.remove("hidden");
    }

    function hideLogin() {
        loginOverlay.classList.add("hidden");
        loginError.classList.add("hidden");
    }

    loginForm.addEventListener("submit", async function (event) {
        event.preventDefault();
        try {
            const response = await fetch("/api/login", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ password: passwordBox.value })
            });

            // 失败响应不保证是 JSON（5xx 可能是空体），解析失败时退回通用文案而不是报成网络错误。
            if (!response.ok) {
                const data = await response.json().catch(function () { return {}; });
                loginError.textContent = data.error || "登录失败";
                loginError.classList.remove("hidden");
                return;
            }

            passwordBox.value = "";
            hideLogin();
            loadGroups();
            resetAndLoad();
        } catch (error) {
            loginError.textContent = "网络错误，请重试";
            loginError.classList.remove("hidden");
        }
    });

    function buildTile(item) {
        const isVideo = item.kind === "video";

        // 图片只做浏览、不响应点击；视频要播放，才用 button 承担交互语义。
        const tile = document.createElement(isVideo ? "button" : "div");
        tile.className = isVideo ? "tile video" : "tile";

        if (isVideo) {
            // 网格不放内嵌 video 元素：每个 video 都是一次 /media 元数据请求，
            // 数十个格子会把移动端带宽与 DOM 压力打满；占位样式 + 点击后播放即可。
            tile.type = "button";
            const play = document.createElement("span");
            play.className = "play";
            play.appendChild(icon("play", "size-10 shrink-0"));
            tile.appendChild(play);
            tile.addEventListener("click", function () { openPlayer(item); });
            return tile;
        }

        const image = document.createElement("img");
        image.loading = "lazy";
        image.alt = "";

        // 解码放到后台线程：原图可达数千像素，同步解码会卡住滚动。
        image.decoding = "async";

        // 回退监听必须先于 src 赋值，否则同步失败时事件可能错过；dataset 防重复回退。
        image.addEventListener("error", function () {
            if (image.dataset.fallback === "1") { return; }
            image.dataset.fallback = "1";
            image.src = "/thumb/" + item.id;
        });

        // 直接取原图：局域网带宽不是瓶颈，而 320px 缩略图铺满单列大图时明显发虚。
        image.src = "/media/" + item.id;

        if (item.width && item.height) {
            // 有宽高：浏览器按属性比例预留高度，加载前后高度一致，不会先矮后高。
            image.width = item.width;
            image.height = item.height;
        } else {
            // 没有宽高：先按接近照片的 16:9 占位，避免塌成 96px 的矮条再撑开（观感上像「宫格变等高」）；
            // 图片就绪后移除占位比例，交回真实高度。
            tile.classList.add("aspect-video");
            image.addEventListener("load", function () {
                tile.classList.remove("aspect-video");
            }, { once: true });
        }

        tile.appendChild(image);

        // 双击看原图全屏：单击仍然无响应，避免滚动过程中的误触。
        tile.addEventListener("dblclick", function () { openPhoto(item); });

        return tile;
    }

    /** 列表查询参数：图片流与视频流共用同一套分页与分组筛选，只有推进轴（offset / cursor）不同。 */
    function itemsQuery(kind) {
        const params = new URLSearchParams({
            limit: String(PAGE_SIZE),
            kind: kind,
            sort: sortMode
        });

        if (groupFilter !== "") {
            params.set("group", groupFilter);
        }

        return params;
    }

    async function loadPage() {
        if (loadingPage || !hasMore) { return; }

        const generation = feedGeneration;
        loadingPage = true;
        loading.classList.remove("hidden");
        let wrapped = false;

        try {
            const params = itemsQuery("image");

            if (sortMode === "random") {
                // 随机序只能按游标推进，首屏用 resetAndLoad 生成的随机起点。
                if (randomCursor !== null) { params.set("cursor", String(randomCursor)); }
                if (randomWrapped && randomStart !== null) {
                    params.set("cursorEnd", String(randomStart));
                }
            } else {
                params.set("offset", String(offset));
            }

            const data = await fetchJson("/api/items?" + params.toString());

            // 等待期间列表被重置（登录、切排序）：这批数据属于上一代，丢弃且不改任何状态。
            if (generation !== feedGeneration) { return; }

            data.items.forEach(function (item) {
                grid.appendChild(buildTile(item));
            });

            if (sortMode === "random") {
                if (!randomWrapped && !data.hasMore) {
                    // 第一段已到 rank 末尾：回绕到 0，取 [0, 起点) 补齐全库。
                    wrapped = true;
                    randomWrapped = true;
                    randomCursor = 0;
                    hasMore = true;
                } else {
                    // 游标由服务端给出（末条 rank + 1）；为 null 表示已到末尾或 rank 未回填。
                    randomCursor = typeof data.nextCursor === "number" ? data.nextCursor : null;
                    hasMore = data.hasMore;
                }
            } else {
                offset += data.items.length;
                hasMore = data.hasMore;
            }

            syncEmptyWithGrid();
        } catch (error) {
            if (generation !== feedGeneration) { return; }
            if (error.message !== "unauthorized") {
                showEmpty("加载失败", "请刷新重试。");
            }
        } finally {
            // 旧代请求不能收尾：loading 与 loadingPage 已经由新代请求接管。
            if (generation === feedGeneration) {
                if (wrapped) {
                    // 回绕后立刻续拉第二段，避免把 loading 收起来又马上显示。
                    loadingPage = false;
                    loadPage();
                } else {
                    loading.classList.add("hidden");
                    loadingPage = false;
                }
            }
        }
    }

    function resetAndLoad() {
        feedGeneration += 1;
        loadingPage = false;

        // 重置走的是图片流：从视频空态切分组 / 排序 / 重新登录都回到图片视图。
        applyViewState("image");
        offset = 0;
        hasMore = true;

        // 随机序每次重载都换起点：同一次浏览内翻页稳定，重新加载才换序。
        randomStart = sortMode === "random" ? newRandomCursor() : null;
        randomCursor = randomStart;
        randomWrapped = false;
        videoItems = [];
        grid.classList.remove("hidden");
        grid.replaceChildren();
        emptyTitle.textContent = EMPTY_IMAGE_TITLE;
        emptyText.textContent = EMPTY_IMAGE_TEXT;
        empty.classList.add("hidden");
        loadPage();
    }

    /** 构建一条视频滑屏：视频铺满让控件贴底，数据就绪前显示转圈提示。 */
    function buildSlide(item) {
        const slide = document.createElement("div");
        slide.className = "relative h-full snap-start overflow-hidden";

        const video = document.createElement("video");
        // 元素铺满滑屏 + object-contain：画面等比居中不裁切，原生控件贴在滑屏底边。
        video.className = "absolute inset-0 size-full object-contain";
        video.src = "/media/" + item.id;
        video.playsInline = true;
        video.preload = "metadata";

        // 播完自动重播当前条；切到下一条时由新的 video 元素接管。
        video.loop = true;

        // 控件默认隐藏，进入即沉浸播放；点画面才呼出（贴滑屏底边），再点画面收起。
        video.controls = false;

        // 加载提示：外层只管显隐，居中排布交给内层，避免 hidden 与 flex 争 display。
        // pointer-events-none 让点击穿透到视频，不会挡住「点画面呼出控件」的手势。
        const loading = document.createElement("div");
        loading.className = "pointer-events-none absolute inset-0";

        const loadingRow = document.createElement("div");
        loadingRow.className = "flex size-full items-center justify-center";

        const spinner = document.createElement("span");
        spinner.className = "size-6 animate-spin rounded-full border-2 border-line border-t-ink motion-reduce:animate-none";
        spinner.setAttribute("aria-hidden", "true");

        loadingRow.appendChild(spinner);
        loading.appendChild(loadingRow);

        // 数据就绪即收起提示；出错也收起，让下面的错误文案可见。
        const hideLoading = function () { loading.classList.add("hidden"); };
        video.addEventListener("canplay", hideLoading);
        video.addEventListener("playing", hideLoading);
        if (video.readyState >= 3) { hideLoading(); }

        slide.addEventListener("click", function (event) {
            // 控件已显示时，底部那条是原生控制栏（暂停 / 进度 / 音量），点击交给它处理，
            // 否则用户一拖进度条就会把控件收起来。
            if (video.controls) {
                const rect = video.getBoundingClientRect();
                if (event.clientY > rect.bottom - CONTROL_BAR_HEIGHT) {
                    return;
                }
            }

            video.controls = !video.controls;
        });

        // 播放失败时把原因显式写在页面上：只有黑屏的话，分不清是编码不支持、404 还是网络中断。
        video.addEventListener("error", function () {
            hideLoading();
            const code = video.error ? video.error.code : "unknown";
            const hint = document.createElement("p");
            hint.className = "absolute inset-x-0 top-1/2 m-0 px-6 text-center text-sm text-white/80";
            hint.textContent = "这条视频无法播放（错误码 " + code + "，地址 /media/" + item.id + "）";
            slide.appendChild(hint);
        });

        slide.appendChild(video);
        slide.appendChild(loading);

        return slide;
    }

    /** 进入视口 60% 才播放、离开即暂停：滑动切换时不会多条同时出声。 */
    function observeSlides() {
        if (slideObserver) {
            slideObserver.disconnect();
        }

        slideObserver = new IntersectionObserver(function (entries) {
            entries.forEach(function (entry) {
                const video = entry.target.querySelector("video");
                if (!video) { return; }

                if (entry.isIntersecting && entry.intersectionRatio >= 0.6) {
                    // 浏览器策略可能拦截有声自动播放，此时交给用户点播放键。
                    video.play().catch(function () {});
                } else {
                    video.pause();
                }
            });
        }, { root: playerTrack, threshold: [0, 0.6, 1] });

        Array.prototype.forEach.call(playerTrack.children, function (slide) {
            slideObserver.observe(slide);
        });
    }

    /** 打开全屏播放器并定位到被点击的那条视频。 */
    function openPlayer(item) {
        const items = videoItems.length > 0 ? videoItems : [item];
        const index = Math.max(0, items.findIndex(function (entry) { return entry.id === item.id; }));

        playerTrack.replaceChildren();
        items.forEach(function (entry) { playerTrack.appendChild(buildSlide(entry)); });

        player.classList.remove("hidden");

        // 顶栏在视频态常驻：高亮切到「视频」，磨砂会透出被盖住的图片流，统一恢复实心。
        applyViewState("video");
        setHeaderStuck(false);

        // 用一条历史记录承载「返回关闭」：移动端系统返回键与右滑手势、桌面端 ESC 都能退出播放器。
        history.pushState({ player: true }, "");

        // play() 留在当前手势内调用，否则会被自动播放策略拦掉。
        const current = playerTrack.children[index];
        const first = current && current.querySelector("video");
        if (first) { first.play().catch(function () {}); }

        // 定位与观察推迟一帧：隐藏态下 clientHeight 可能读到 0，导致 scrollTop 落在错误位置。
        requestAnimationFrame(function () {
            playerTrack.scrollTop = index * playerTrack.clientHeight;
            observeSlides();
        });
    }

    /** 关闭播放器；fromPopState 为 true 表示由返回动作触发，不能再回退历史。 */
    function closePlayer(fromPopState) {
        if (slideObserver) {
            slideObserver.disconnect();
            slideObserver = null;
        }

        playerTrack.replaceChildren();
        player.classList.add("hidden");

        // 播放器内滚动不派发 window scroll，退出后按图片流的滚动位置强制重算顶栏状态。
        syncHeader(true);

        // 播放器背后始终是图片流，退出即把高亮与空态交还给网格。
        restoreImageView();

        if (!fromPopState && history.state && history.state.player) {
            history.back();
        }
    }

    /** 全屏预览单张图片：只加载原图，靠 max-h-full / max-w-full 等比适配屏幕。 */
    function openPhoto(item) {
        photoImage.src = "/media/" + item.id;
        photo.classList.remove("hidden");

        // 与播放器共用「返回关闭」语义：压一条历史记录，系统返回键与右滑手势都能退出。
        history.pushState({ photo: true }, "");
    }

    /** 关闭全屏图片；fromPopState 为 true 时不再回退历史。 */
    function closePhoto(fromPopState) {
        photoImage.removeAttribute("src");
        photo.classList.add("hidden");

        if (!fromPopState && history.state && history.state.photo) {
            history.back();
        }
    }

    /** 关闭最上层遮罩：图片预览优先于播放器。返回键与 ESC 共用这一顺序。 */
    function closeTopOverlay(fromPopState) {
        if (isShown(photo)) {
            closePhoto(fromPopState);
            return;
        }

        if (isShown(player)) {
            closePlayer(fromPopState);
        }
    }

    // 点击任意处退出。不能直接把 closePhoto 当处理器——事件对象会被当成 fromPopState 用。
    photo.addEventListener("click", function () { closePhoto(false); });

    // 返回键 / 右滑手势：先退出图片预览，再退出播放器。
    window.addEventListener("popstate", function () { closeTopOverlay(true); });

    document.addEventListener("keydown", function (event) {
        if (event.key === "Escape") {
            closeTopOverlay(false);
        }
    });

    // 视图切换：图片流与视频流各自独立分页，重复点击当前视图不重新拉取。
    const VIEW_TABS = [
        { element: imageTab, kind: "image" },
        { element: videoTab, kind: "video" }
    ];

    /** 同步 tab 的按下态与配色；类名与 index.html 里的初始值保持一致。 */
    function applyViewState(kind) {
        VIEW_TABS.forEach(function (tab) {
            const active = tab.kind === kind;
            tab.element.setAttribute("aria-pressed", String(active));
            tab.element.classList.toggle("text-ink", active);
            tab.element.classList.toggle("text-ink-muted", !active);
        });
    }

    /** 回到图片流视图：高亮「图片」并把空态交还给网格内容。 */
    function restoreImageView() {
        applyViewState("image");
        grid.classList.remove("hidden");
        emptyTitle.textContent = EMPTY_IMAGE_TITLE;
        emptyText.textContent = EMPTY_IMAGE_TEXT;
        syncEmptyWithGrid();
    }

    /**
     * 视频入口：没有列表页，点 tab 即拉一页视频并直接进全屏播放器。
     * 播放器翻页范围就是这一页，关闭后回到背后的图片流。
     */
    async function openVideoPlayer() {
        // 连点「视频」会重复拉取并多次 pushState；播放器已开着时也不该重建列表。
        if (openingVideos || isShown(player)) {
            return;
        }

        openingVideos = true;
        applyViewState("video");
        empty.classList.add("hidden");
        loading.classList.add("hidden");

        try {
            // 每次打开播放器都换一次随机起点：视频顺序与图片流互不干扰。
            const params = itemsQuery("video");

            if (sortMode === "random") {
                params.set("cursor", String(newRandomCursor()));
            } else {
                params.set("offset", "0");
            }

            const data = await fetchJson("/api/items?" + params.toString());
            videoItems = data.items;

            if (videoItems.length === 0) {
                // 视频无内容：图片流会让位，让空态独占主区域并垂直居中；
                // 文案与图片流共用一组通用提示，tab 高亮保持在「视频」。
                grid.classList.add("hidden");
                showEmpty(EMPTY_IMAGE_TITLE, EMPTY_IMAGE_TEXT);
                return;
            }

            openPlayer(videoItems[0]);
        } catch (error) {
            if (error.message !== "unauthorized") {
                grid.classList.add("hidden");
                showEmpty("视频加载失败", "请刷新重试。");
            }
        } finally {
            openingVideos = false;
        }
    }

    // 图片 tab：播放器开着就先退出（底栏此时可见）；否则只切高亮，网格一直在背后无需重新拉取。
    imageTab.addEventListener("click", function () {
        if (isShown(player)) {
            closePlayer();
            return;
        }

        restoreImageView();
    });

    videoTab.addEventListener("click", function () {
        openVideoPlayer();
    });

    /** 按当前筛选同步清除按钮：只在真正选中某个分组（含未分组）时出现。 */
    function syncClearGroupButton() {
        clearGroupButton.classList.toggle("hidden", groupFilter === "");
    }

    /** 载入分组选项：真实分组在前，「未分组」排在最后；没有真实分组时禁用下拉。 */
    async function loadGroups() {
        try {
            const data = await fetchJson("/api/groups");

            // 模板只留「全部分组」哨兵，其余重建：重复登录不能叠加旧选项。
            groupSelect.options.length = 1;
            data.groups.forEach(function (group) {
                const option = document.createElement("option");
                option.value = String(group.id);
                option.textContent = group.name + "（" + group.itemCount + "）";
                groupSelect.appendChild(option);
            });

            // 未分组是查询语义而非记录，固定取 0 并排在真实分组之后。
            const ungrouped = document.createElement("option");
            ungrouped.value = "0";
            ungrouped.textContent = "未分组";
            groupSelect.appendChild(ungrouped);

            groupSelect.disabled = data.groups.length === 0;
            groupSelect.value = groupFilter;
            syncClearGroupButton();
        } catch (error) {
            // 分组只是筛选增强：拉取失败时保留现有选项，主列表照常可用。
        }
    }

    /** 切换分组筛选：播放器数据来自旧条件，先退出再按新条件重取。 */
    function applyGroupFilter(value) {
        groupFilter = value;
        groupSelect.value = value;
        syncClearGroupButton();

        if (isShown(player)) {
            closePlayer();
        }

        resetAndLoad();
        window.scrollTo(0, 0);
    }

    groupSelect.addEventListener("change", function () {
        applyGroupFilter(groupSelect.value);
    });

    clearGroupButton.addEventListener("click", function () {
        applyGroupFilter("");
    });

    /** 同步排序按钮的图标与可读文本：列表图标 = 顺序，交叉箭头 = 随机。 */
    function updateSortButton() {
        const random = sortMode === "random";

        sortIcon.setAttribute("href", random ? "/icons.svg#i-shuffle" : "/icons.svg#i-list-ordered");
        sortButton.setAttribute(
            "aria-label",
            random ? "当前随机排序，点击切换为顺序" : "当前顺序排列，点击切换为随机");
    }

    sortButton.addEventListener("click", function () {
        sortMode = sortMode === "random" ? "recent" : "random";

        try {
            localStorage.setItem("zhaiphotos.sort", sortMode);
        } catch (error) {
            // 存不下不影响本次会话的排序效果。
        }

        // 播放器里的顺序同样来自该设置，先退出再重载，避免两组数据错位。
        if (isShown(player)) {
            closePlayer();
        }

        updateSortButton();
        resetAndLoad();
        window.scrollTo(0, 0);
    });

    // 顶栏滚动态：内容钻进栏下就换成半透明 + 背景模糊（磨砂），回到顶部再恢复实心。
    // 只切类名，不写内联 style（CSP 的 style-src 只允许同源样式表）；
    // 两个背景类必须互斥，同元素并存时生效顺序取决于产物里的规则顺序，不可依赖。
    function setHeaderStuck(stuck) {
        if (stuck === headerStuck) {
            return;
        }
        headerStuck = stuck;
        header.classList.toggle("bg-surface-raised", !stuck);
        header.classList.toggle("bg-surface-raised/80", stuck);
        header.classList.toggle("backdrop-blur-md", stuck);
    }

    /** 按页面滚动位置同步顶栏；force 用于播放器退出后无条件重算（播放器内滚动不触发 window scroll）。 */
    function syncHeader(force) {
        const stuck = window.scrollY > 0;
        if (force) {
            headerStuck = !stuck;
        }
        setHeaderStuck(stuck);
    }

    /** 距底部不足一屏时继续拉页。 */
    function isNearBottom() {
        return window.innerHeight + window.scrollY >= document.body.offsetHeight - NEAR_BOTTOM_GAP;
    }

    // 滚动事件频率高于绘制，每帧合并一次：避免滚动过程中反复读 offsetHeight 触发布局。
    let scrollFrame = 0;

    function onScroll() {
        if (scrollFrame) { return; }

        scrollFrame = requestAnimationFrame(function () {
            scrollFrame = 0;
            syncHeader();
            if (isNearBottom()) {
                loadPage();
            }
        });
    }

    window.addEventListener("scroll", onScroll, { passive: true });

    // 刷新后浏览器可能恢复到非零滚动位置且不再派发 scroll，初始化时先同步一次。
    syncHeader();

    applyViewState("image");
    updateSortButton();
    loadGroups();

    fetchJson("/api/items?limit=1").then(function () {
        resetAndLoad();
    }).catch(function (error) {
        if (error.message !== "unauthorized") {
            showEmpty("无法连接服务", "请检查网络后重试。");
        }
    });
})();
