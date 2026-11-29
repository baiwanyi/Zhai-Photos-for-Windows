/*
 * 本地预览服务器（仅开发期使用，不参与打包、不被嵌入程序集）。
 * 职责：启动时先重建 dist 产物，之后监听 src 变化自动重建，再按 src/images 的本地素材 mock 接口，
 *      便于快速核对样式与交互，不必手动跑构建或打开桌面端设置页。
 * 复用约定：只用 Node 内置模块；构建复用 package.json 的 build 链（图标/素材/样式/模板/脚本成套产出）；
 *          素材目录不存在或为空时回落到合成数据，预览始终可用；
 *          媒体响应支持 Range（视频可拖进度条），静态文件按扩展名白名单返回并禁缓存。
 * 关键约束：只读取 src/images（本地素材，不入库），绝不触碰真实媒体库；
 *          文件路径来自启动时的目录枚举、请求只按 id 查表，不拼接请求路径；
 *          ZHAIPHOTOS_PREVIEW_NO_BUILD=1 可关闭自动构建（CI 或只想看现有产物时）；
 *          鉴权、CSP 与限流均未实现，行为结论必须以真实服务为准（桌面端开启局域网访问后访问 :8756）。
 */
import { spawn } from "node:child_process";
import { createReadStream, watch } from "node:fs";
import { readdir, stat } from "node:fs/promises";
import { createServer } from "node:http";
import path from "node:path";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const WEB_ROOT = path.resolve(HERE, "..");
const DIST = path.join(WEB_ROOT, "dist");
const SRC_DIR = path.join(WEB_ROOT, "src");
const MEDIA_DIRECTORY = path.join(SRC_DIR, "images");
const PORT = Number(process.env.ZHAIPHOTOS_PREVIEW_PORT ?? 5173);

/** 关闭自动构建（启动构建 + 监听重建）；产物已就绪、只想看页面时用。 */
const AUTO_BUILD = process.env.ZHAIPHOTOS_PREVIEW_NO_BUILD !== "1";

// 设为 1 时模拟「已设密码」：接口先返回 401，登录成功后下发 pa_token=preview，
// 用于核对登录卡片的样式；静态资源不参与鉴权（真实服务在鉴权后，此处为预览便利放宽）。
const REQUIRE_LOGIN = process.env.ZHAIPHOTOS_PREVIEW_REQUIRE_LOGIN === "1";

const CONTENT_TYPES = new Map([
    [".html", "text/html; charset=utf-8"],
    [".css", "text/css; charset=utf-8"],
    [".js", "text/javascript; charset=utf-8"],
    [".svg", "image/svg+xml"],
]);

const IMAGE_TYPES = new Map([
    [".jpg", "image/jpeg"],
    [".jpeg", "image/jpeg"],
    [".png", "image/png"],
    [".webp", "image/webp"],
    [".gif", "image/gif"],
    [".avif", "image/avif"],
]);

const VIDEO_TYPES = new Map([
    [".mp4", "video/mp4"],
    [".m4v", "video/mp4"],
    [".webm", "video/webm"],
    [".mov", "video/quicktime"],
]);

const ITEM_TOTAL = 137;

/** 生成占位图：不同 id 用不同色相，便于分辨磁贴与分页是否正常。 */
function placeholderSvg(text, hue) {
    return `<svg xmlns="http://www.w3.org/2000/svg" width="800" height="800" viewBox="0 0 800 800">`
        + `<rect width="800" height="800" fill="hsl(${hue} 45% 32%)"/>`
        + `<text x="400" y="440" font-family="Segoe UI, sans-serif" font-size="140"`
        + ` fill="rgba(255,255,255,0.85)" text-anchor="middle">${text}</text>`
        + `</svg>`;
}

/**
 * 扫描 src/images：按文件名排序后编号，id 即数组下标 + 1。
 * 返回的 files 只保存「id → 路径/类型」，items 只带用于 JSON 的字段（绝不含路径）。
 */
async function loadLibrary() {
    const items = [];
    const files = new Map();

    let entries;

    try {
        entries = await readdir(MEDIA_DIRECTORY, { withFileTypes: true });
    } catch {
        // 目录不存在（如刚 clone 未放素材）属正常情况，回落到合成数据。
        return { items, files };
    }

    const media = entries
        .filter((entry) => entry.isFile())
        .map((entry) => {
            const extension = path.extname(entry.name).toLowerCase();
            const imageType = IMAGE_TYPES.get(extension);
            const videoType = VIDEO_TYPES.get(extension);

            if (imageType) {
                return { name: entry.name, kind: "image", contentType: imageType };
            }

            return videoType
                ? { name: entry.name, kind: "video", contentType: videoType }
                : null;
        })
        .filter((entry) => entry !== null)
        .sort((left, right) => left.name.localeCompare(right.name, "zh-CN"));

    media.forEach((entry, index) => {
        const id = index + 1;

        items.push({
            id,
            fileName: entry.name,
            kind: entry.kind,
            width: null,
            height: null,
            durationMs: null,
            // 页面只展示收藏内容，预览素材一律视为已收藏。
            isFavorite: true,
            takenUtc: new Date(Date.UTC(2026, 0, 1 + (index % 300))).toISOString(),
        });

        files.set(id, {
            path: path.join(MEDIA_DIRECTORY, entry.name),
            kind: entry.kind,
            contentType: entry.contentType,
        });
    });

    return { items, files };
}

/**
 * 跑一遍 package.json 的 build 链：图标、素材、样式、模板、脚本一起产出，
 * 避免只重建样式时 dist 里的 HTML 与 JS 版本错位。
 */
function build(reason) {
    return new Promise((resolve) => {
        const started = Date.now();
        // 单字符串 + shell：Windows 上 pnpm 是 .cmd，且避免 DEP0190（args 与 shell 组合的转义警告）。
        const child = spawn("pnpm run build", {
            cwd: WEB_ROOT,
            shell: true,
            stdio: ["ignore", "pipe", "pipe"],
        });

        let output = "";
        child.stdout.on("data", (chunk) => { output += chunk; });
        child.stderr.on("data", (chunk) => { output += chunk; });

        child.on("close", (code) => {
            if (code === 0) {
                console.log(`[${reason}] 产物已重建（${Date.now() - started} ms）`);
            } else {
                // 构建失败不阻断预览：继续用上一版产物，错误信息留在终端。
                console.error(`[${reason}] 构建失败（退出码 ${code}）：\n${output.trim()}`);
            }

            resolve();
        });
    });
}

if (AUTO_BUILD) {
    await build("启动");
}

const library = await loadLibrary();

/** 合成数据池：每 4 条一个视频，收藏每 7 条一个；仅在素材目录为空时使用。 */
function syntheticItems() {
    const items = [];

    for (let index = 0; index < ITEM_TOTAL; index += 1) {
        const isVideo = index % 4 === 0;

        items.push({
            id: index + 1,
            fileName: `${isVideo ? "clip" : "photo"}-${String(index + 1).padStart(3, "0")}`
                + `${isVideo ? ".mp4" : ".jpg"}`,
            kind: isVideo ? "video" : "image",
            width: 1600,
            height: 1200,
            durationMs: isVideo ? 12_000 : null,
            isFavorite: true,
            takenUtc: new Date(Date.UTC(2026, 0, 1 + (index % 300))).toISOString(),
        });
    }

    return items;
}

/** 按 kind / q 过滤条目；有真实素材时用素材，否则用合成数据。 */
function selectPool(kind, query) {
    const source = library.items.length > 0 ? library.items : syntheticItems();
    const normalized = query.trim().toLowerCase();

    // 与服务端一致：只返回收藏条目（预览素材一律视为已收藏，否则几乎看不到内容）。
    return source.filter((item) =>
        item.isFavorite
        && (!kind || item.kind === kind)
        && (!normalized || item.fileName.toLowerCase().includes(normalized)));
}

/** 分页返回条目。 */
function buildItems(offset, limit, kind, query) {
    const pool = selectPool(kind, query);
    const items = pool.slice(offset, offset + limit);

    return { hasMore: offset + items.length < pool.length, items };
}

function json(response, status, payload) {
    const body = JSON.stringify(payload);

    response.writeHead(status, {
        "Content-Type": "application/json; charset=utf-8",
        "Content-Length": Buffer.byteLength(body),
        "Cache-Control": "no-store",
    });

    response.end(body);
}

function notFound(response) {
    response.writeHead(404, { "Content-Type": "text/plain; charset=utf-8" });
    response.end("Not Found");
}

function isAuthorized(request) {
    if (!REQUIRE_LOGIN) {
        return true;
    }

    return (request.headers.cookie ?? "")
        .split(";")
        .some((pair) => pair.trim() === "pa_token=preview");
}

/** 解析单区间 Range；返回 null（无/Range 非法可忽略）、{ unsatisfiable } 或 { start, end }。 */
function parseRange(header, size) {
    const match = /^bytes=(\d*)-(\d*)$/.exec(header ?? "");

    if (!match || (match[1] === "" && match[2] === "")) {
        return null;
    }

    let start = match[1] === "" ? null : Number(match[1]);
    let end = match[2] === "" ? null : Number(match[2]);

    if (start === null) {
        // 后缀范围 bytes=-N：最后 N 个字节。
        if (end <= 0) {
            return { unsatisfiable: true };
        }

        start = Math.max(0, size - end);
        end = size - 1;
    } else if (end === null || end >= size) {
        end = size - 1;
    }

    return start >= size || start > end ? { unsatisfiable: true } : { start, end };
}

/** 流式返回素材文件，支持 Range（视频拖动进度条依赖）。 */
async function streamMedia(request, response, file) {
    let info;

    try {
        info = await stat(file.path);
    } catch {
        notFound(response);
        return;
    }

    if (!info.isFile()) {
        notFound(response);
        return;
    }

    const range = parseRange(request.headers.range, info.size);

    if (range?.unsatisfiable) {
        // 显式 Content-Length: 0：缺省时响应以连接关闭收尾，部分客户端会读不到 416。
        response.writeHead(416, {
            "Content-Range": `bytes */${info.size}`,
            "Content-Length": 0,
        });
        response.end();
        return;
    }

    const shared = {
        "Content-Type": file.contentType,
        "Accept-Ranges": "bytes",
        "Cache-Control": "no-store",
    };

    if (range) {
        response.writeHead(206, {
            ...shared,
            "Content-Length": range.end - range.start + 1,
            "Content-Range": `bytes ${range.start}-${range.end}/${info.size}`,
        });
        createReadStream(file.path, { start: range.start, end: range.end }).pipe(response);
        return;
    }

    response.writeHead(200, { ...shared, "Content-Length": info.size });
    createReadStream(file.path).pipe(response);
}

async function serveStatic(response, pathname) {
    const relative = pathname === "/" ? "/index.html" : pathname;
    const extension = path.extname(relative).toLowerCase();

    if (!CONTENT_TYPES.has(extension)) {
        notFound(response);
        return;
    }

    const fullPath = path.resolve(DIST, `.${relative}`);

    // 目录遍历防线：规范化后必须仍在 dist 内。
    if (!fullPath.startsWith(`${DIST}${path.sep}`)) {
        notFound(response);
        return;
    }

    try {
        const info = await stat(fullPath);

        if (!info.isFile()) {
            notFound(response);
            return;
        }

        response.writeHead(200, {
            "Content-Type": CONTENT_TYPES.get(extension),
            "Content-Length": info.size,
            // 禁缓存：改完 CSS 刷新即生效，避免与浏览器启发式缓存混淆。
            "Cache-Control": "no-store",
        });

        createReadStream(fullPath).pipe(response);
    } catch {
        notFound(response);
    }
}

const server = createServer(async (request, response) => {
    const url = new URL(request.url ?? "/", "http://localhost");
    const { pathname } = url;

    if (pathname === "/api/health") {
        json(response, 200, { status: "ok" });
        return;
    }

    if (pathname === "/api/login" && request.method === "POST") {
        response.writeHead(200, {
            "Content-Type": "application/json; charset=utf-8",
            "Set-Cookie": "pa_token=preview; HttpOnly; SameSite=Lax; Path=/; Max-Age=28800",
        });
        response.end(JSON.stringify({ ok: true }));
        return;
    }

    if (pathname === "/api/logout") {
        response.writeHead(200, {
            "Content-Type": "application/json; charset=utf-8",
            "Set-Cookie": "pa_token=; HttpOnly; SameSite=Lax; Path=/; Max-Age=0",
        });
        response.end(JSON.stringify({ ok: true }));
        return;
    }

    if (pathname.startsWith("/api/") && !isAuthorized(request)) {
        json(response, 401, { error: "未登录或会话已过期。" });
        return;
    }

    if (pathname === "/api/items") {
        const offset = Number(url.searchParams.get("offset") ?? 0) || 0;
        const limit = Math.min(Number(url.searchParams.get("limit") ?? 60) || 60, 200);

        json(response, 200, buildItems(
            offset,
            limit,
            url.searchParams.get("kind") ?? "",
            url.searchParams.get("q") ?? ""));
        return;
    }

    const itemMatch = /^\/api\/items\/(\d+)$/.exec(pathname);

    if (itemMatch) {
        const id = Number(itemMatch[1]);
        const item = selectPool("", "").find((entry) => entry.id === id);

        if (!item) {
            json(response, 404, { error: "条目不存在。" });
            return;
        }

        json(response, 200, { ...item, fileSize: 1024 * 1024, modifiedUtc: item.takenUtc });
        return;
    }

    const thumbMatch = /^\/thumb\/(\d+)$/.exec(pathname);

    if (thumbMatch) {
        const id = Number(thumbMatch[1]);
        const file = library.files.get(id);

        if (file) {
            // 真实素材直接返回原图（浏览器负责缩放）；视频没有缩略图，与真实服务一致返回 404。
            if (file.kind === "video") {
                notFound(response);
                return;
            }

            await streamMedia(request, response, file);
            return;
        }

        const body = Buffer.from(placeholderSvg(String(id), (id * 47) % 360), "utf8");

        response.writeHead(200, {
            "Content-Type": "image/svg+xml",
            "Content-Length": body.length,
            "Cache-Control": "no-store",
        });
        response.end(body);
        return;
    }

    const mediaMatch = /^\/media\/(\d+)$/.exec(pathname);

    if (mediaMatch) {
        const id = Number(mediaMatch[1]);
        const file = library.files.get(id);

        if (file) {
            await streamMedia(request, response, file);
            return;
        }

        // 合成数据模式下：视频没有可用的合成 mp4，返回 404 让播放器显示空状态；
        // 图片返回大尺寸占位图，用于观察查看器的两级加载（先缩略图、后原图）。
        if (id % 4 === 1) {
            notFound(response);
            return;
        }

        const body = Buffer.from(placeholderSvg(`#${id}`, (id * 47) % 360), "utf8");

        response.writeHead(200, {
            "Content-Type": "image/svg+xml",
            "Content-Length": body.length,
            "Cache-Control": "no-store",
        });
        response.end(body);
        return;
    }

    await serveStatic(response, pathname);
});

server.on("error", (error) => {
    console.error(`预览服务启动失败：${error.message}`);
    process.exitCode = 1;
});

server.listen(PORT, () => {
    console.log(`预览地址：http://localhost:${PORT}/`);
    console.log(library.items.length > 0
        ? `素材：${library.items.length} 个文件（${MEDIA_DIRECTORY}）`
        : `素材：合成数据（${MEDIA_DIRECTORY} 内无可用文件）`);
    console.log(REQUIRE_LOGIN ? "登录：已开启（任意密码可进入）" : "登录：已关闭（直接进入列表）");
});

if (AUTO_BUILD) {
    // 监听 src 变化并重建；构建写的是 dist，不在监听范围内，不会自触发。
    let debounceTimer = null;
    let building = false;
    let queued = false;

    const scheduleBuild = (reason) => {
        clearTimeout(debounceTimer);
        debounceTimer = setTimeout(async () => {
            if (building) {
                queued = true;
                return;
            }

            building = true;
            await build(reason);
            building = false;

            if (queued) {
                queued = false;
                scheduleBuild("排队中的改动");
            }
        }, 150);
    };

    // 必须保留 watcher 引用：未被引用的 FSWatcher 可能被 GC 回收，监听会静默失效。
    const sourceWatcher = watch(SRC_DIR, { recursive: true }, (event, filename) => {
        const name = (filename ?? "").replace(/\\/g, "/");

        // 预览素材不参与构建：它们由 /media 直接流式返回，重建只会白等。
        if (name.startsWith("images/")) {
            return;
        }

        scheduleBuild(`改动 ${name || "未知文件"}`);
    });

    process.on("SIGINT", () => {
        sourceWatcher.close();
        process.exit(0);
    });

    console.log(`自动重建：监听 ${SRC_DIR}（设 ZHAIPHOTOS_PREVIEW_NO_BUILD=1 可关闭）`);
}
