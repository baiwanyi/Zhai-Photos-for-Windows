/*
 * 页面脚本搬运与安全守卫。
 * 职责：把 src/app.js 复制到 dist/app.js，并在构建期拦截被禁用的危险写入方式。
 * 复用约定：脚本保持无构建依赖（IIFE + 原生 DOM），不引入打包器，产物与源码等价。
 * 关键约束：源码一旦出现 innerHTML 即构建失败——页面展示的用户数据只能经 textContent 写入，
 *          拼接 HTML 会把文件名变成 XSS 注入面；产物入库，dotnet build 不依赖 Node。
 */
import { mkdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const WEB_ROOT = path.join(HERE, "..");
const SOURCE = path.join(WEB_ROOT, "src", "app.js");
const OUTPUT = path.join(WEB_ROOT, "dist", "app.js");

const source = await readFile(SOURCE, "utf8");

// 剥离注释后再检测：文件头与行内注释会说明「禁止这种写法」，不能把说明本身当成违规。
const code = source
    .replace(/\/\*[\s\S]*?\*\//g, "")
    .replace(/(?<!:)\/\/[^\n]*/g, "");

// 守卫：只允许 textContent / replaceChildren / createElement，不允许任何 HTML 字符串写入。
if (/\binnerHTML\b/.test(code) || /\binsertAdjacentHTML\b/.test(code)) {
    throw new Error("不安全的 HTML 写入：页面脚本必须用 textContent 写入用户数据。");
}

await mkdir(path.dirname(OUTPUT), { recursive: true });
await writeFile(OUTPUT, source, "utf8");

console.log(`app.js：${Buffer.byteLength(source, "utf8")} 字节`);
