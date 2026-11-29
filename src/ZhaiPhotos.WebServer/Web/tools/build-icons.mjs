/*
 * lucide 图标子集生成器。
 * 职责：从 lucide-static 取用到的图标，拼成单个 sprite（dist/icons.svg），供页面以 <use> 引用。
 * 复用约定：图标名统一加 i- 前缀（#i-play），描边属性挂在 symbol 上，颜色继承 currentColor。
 * 关键约束：只登记页面真正用到的图标——全量 sprite 有数百 KB，移动端首屏传输会明显变慢；
 *          产物入库，dotnet build 不依赖 Node（CI 无 Node 时用仓库内产物）。
 */
import { mkdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const WEB_ROOT = path.join(HERE, "..");
const ICON_DIR = path.join(WEB_ROOT, "node_modules", "lucide-static", "icons");
const OUTPUT = path.join(WEB_ROOT, "dist", "icons.svg");

// 与 src/index.html、src/app.js 中出现的图标引用一一对应。
const ICONS = ["image", "video", "shuffle", "list-ordered", "play", "log-out", "x"];

const SYMBOL_ATTRS =
    'viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"'
    + ' stroke-linecap="round" stroke-linejoin="round"';

const symbols = [];

for (const name of ICONS) {
    const svg = await readFile(path.join(ICON_DIR, `${name}.svg`), "utf8");

    // 仅保留 <svg> 内侧图元，外层换成 <symbol>：sprite 里不能嵌套 <svg>。
    const body = svg.replace(/^[\s\S]*?<svg[^>]*>/, "").replace(/<\/svg>\s*$/, "").trim();
    symbols.push(`<symbol id="i-${name}" ${SYMBOL_ATTRS}>${body}</symbol>`);
}

const output = `<svg xmlns="http://www.w3.org/2000/svg">${symbols.join("")}</svg>\n`;

await mkdir(path.dirname(OUTPUT), { recursive: true });
await writeFile(OUTPUT, output, "utf8");

console.log(`icons.svg：${ICONS.length} 个图标，${Buffer.byteLength(output, "utf8")} 字节`);
