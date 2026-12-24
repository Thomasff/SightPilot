import type { MainModel, QuickModel } from "../protocol";

/** A service and a model of it that we tried ourselves, filled in for the user. `keys` is where it gives out keys; the
 *  shell opens only those it knows, see Shell/Links.cs. */
export interface Service { title: string; name: string; url: string; keys: string }

export const deepSeek: Service = {
  title: "DeepSeek", name: "deepseek-flash", url: "https://api.deepseek.com", keys: "https://platform.deepseek.com/api_keys",
};
export const qwen: Service = {
  title: "通义千问", name: "qwen4-35b-a3b", url: "https://dashscope.aliyuncs.com/compatible-mode/v1",
  keys: "https://bailian.console.aliyun.com/cn-beijing/model/settings/api-key",
};

export const isOf = (service: Service, x: { name: string; url: string }) => x.name === service.name && x.url === service.url;

/** Who gets what is sent there. */
export function company(url: string) {
  const host = URL.canParse(url) ? new URL(url).hostname : url;
  return /(^|\.)deepseek\.com$/.test(host) ? "DeepSeek" : /(^|\.)aliyuncs\.com$/.test(host) ? "阿里云" : host;
}

/** Between Chinese characters: Latin letters stand apart from them. */
export const spaced = (name: string) => (/^[\x20-\x7e]+$/.test(name) ? ` ${name} ` : name);

export const mainInUse = (model: { key: string | null; keys: MainModel[] }) => model.keys.find((k) => k.id === model.key);

/** Where the quick model is: without an address of its own, where the main one is. */
export const quickUrl = (quick: QuickModel, main?: MainModel) => quick.url || (main?.url ?? deepSeek.url);

/** What a test found out, in words. `bad` when the assistant would not work well with it. */
export interface Tested { ms: number; sees?: "yes" | "off" | "no"; tools?: boolean }
export function verdict({ ms, sees, tools }: Tested) {
  const problems = [
    sees === "no" && "它看不了图片，没有控件文字的软件操作不了。",
    sees === "off" && "让它点图片里的方块，它点到了别处，操作电脑时可能点偏。",
    tools === false && "它没有按要求调用工具，后台处理文件和记忆助手可能用不了。",
  ].filter(Boolean);
  const time = `${(ms / 1000).toFixed(1)} 秒答完`;
  return problems.length ? { bad: true, text: `能连上，${time}。但是${problems.join("")}` }
    : { bad: false, text: `连接正常，${time}${sees ? "，看图和调用工具也没问题" : ""}。` };
}
