/*
 * 页面模板搬运与 CSP 守卫。
 * 职责：把 src/index.html 复制到 dist/index.html，并在构建期拦截会被 CSP 拦截的写法。
 * 复用约定：模板保持零构建语法（不引入模板引擎），产物与源码等价。
 * 关键约束：页面不得出现内联 style 属性（style-src 'self' 会拦截）；
 *          不得出现内联脚本（script-src 'self' 会拦截），脚本只能以 <script src> 引入；
 *          hidden 不得与布局类同元素（外层只负责显隐，排布交给内层容器）；
 *          产物入库，dotnet build 不依赖 Node。
 */
import { mkdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const WEB_ROOT = path.join(HERE, "..");
const SOURCE = path.join(WEB_ROOT, "src", "index.html");
const OUTPUT = path.join(WEB_ROOT, "dist", "index.html");

const html = await readFile(SOURCE, "utf8");

// 剥离 HTML 注释后再检测：文件头会说明「禁止哪些写法」，不能把说明本身当成违规。
const markup = html.replace(/<!--[\s\S]*?-->/g, "");

// 守卫 A：CSP 的 style-src 'self' 不允许内联 style 属性，样式必须落在 app.css。
if (/\sstyle\s*=/i.test(markup)) {
    throw new Error("index.html 不得使用内联 style 属性：CSP 的 style-src 只允许同源样式表。");
}

// 守卫 B：CSP 的 script-src 'self' 不允许内联脚本，只允许 <script src="..."></script>。
for (const match of markup.matchAll(/<script\b[^>]*>([\s\S]*?)<\/script>/gi)) {
    if (match[1].trim().length > 0) {
        throw new Error("index.html 不得包含内联脚本：CSP 的 script-src 只允许同源脚本文件。");
    }
}

// 守卫 C：hidden 不得与布局类同元素——两者争的都是 display，只能靠 !important 压制，
// 一旦样式表调整就会静默失效（遮罩常显或永不出现）。外层管显隐，内层管排布。
const LAYOUT_DISPLAY_CLASSES = new Set([
    "block", "inline-block", "inline", "flex", "inline-flex",
    "grid", "inline-grid", "table", "inline-table", "contents", "flow-root",
]);

// 去掉 md: / hover: 之类变体前缀，取裸类名后再比对。
const bareClass = (token) => {
    const separator = token.lastIndexOf(":");
    return separator >= 0 ? token.slice(separator + 1) : token;
};

for (const match of markup.matchAll(/\sclass="([^"]*)"/g)) {
    const tokens = match[1].split(/\s+/).filter(Boolean);

    if (!tokens.includes("hidden")) {
        continue;
    }

    const conflict = tokens.find((token) => LAYOUT_DISPLAY_CLASSES.has(bareClass(token)));

    if (conflict) {
        throw new Error(`class 中 hidden 与 ${conflict} 冲突：请把布局类移到内层元素（${match[1]}）。`);
    }
}

await mkdir(path.dirname(OUTPUT), { recursive: true });
await writeFile(OUTPUT, html, "utf8");

console.log(`index.html：${Buffer.byteLength(html, "utf8")} 字节`);
