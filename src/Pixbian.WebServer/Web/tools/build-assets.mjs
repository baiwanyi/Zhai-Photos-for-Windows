/*
 * 静态素材搬运（构建期使用，不参与运行时）。
 * 职责：把 src 下的独立静态文件（当前为品牌图标 icon.svg）复制到 dist，供服务端按资源表返回。
 * 复用约定：dist 是唯一被嵌入程序集的目录；新增素材只需登记到 ASSETS，C# 路由无需改动。
 * 关键约束：只搬运允许的扩展名，并在构建期拦截 <script>、事件属性与 <foreignObject>——
 *          这些在 <img> 中虽不执行，但同一文件将来若被内联引用就会成为注入面，必须留闸门。
 */
import { mkdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const WEB_ROOT = path.join(HERE, "..");
const SOURCE_DIR = path.join(WEB_ROOT, "src");
const DIST = path.join(WEB_ROOT, "dist");

// 与 index.html 中引用的路径一一对应；manifest 决定「添加到主屏幕」后的独立窗口表现。
const ASSETS = ["icon.svg", "manifest.webmanifest"];

for (const name of ASSETS) {
    const source = await readFile(path.join(SOURCE_DIR, name), "utf8");

    if (/<script\b/i.test(source)
        || /\son[a-z]+\s*=/i.test(source)
        || /<foreignObject\b/i.test(source)) {
        throw new Error(`${name} 含脚本或事件属性：静态素材不得携带可执行内容。`);
    }

    await mkdir(DIST, { recursive: true });
    await writeFile(path.join(DIST, name), source, "utf8");
    console.log(`${name}：${Buffer.byteLength(source, "utf8")} 字节`);
}
