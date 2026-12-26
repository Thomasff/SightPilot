import type { MainModel, QuickModel } from "../protocol";
import { t } from "../text";

/** A service and a model of it that we tried ourselves, filled in for the user. `keys` is where it gives out keys; the
 *  shell opens only those it knows, see Shell/Links.cs. */
export interface Service { title: string; name: string; url: string; keys: string }

export const deepSeek: Service = {
  get title() { return t("key.deepSeek"); },
  name: "deepseek-flash", url: "https://api.deepseek.com", keys: "https://platform.deepseek.com/api_keys",
};
export const qwen: Service = {
  get title() { return t("key.qwen"); },
  name: "qwen4-35b-a3b", url: "https://dashscope.aliyuncs.com/compatible-mode/v1",
  keys: "https://bailian.console.aliyun.com/cn-beijing/model/settings/api-key",
};

export const isOf = (service: Service, x: { name: string; url: string }) => x.name === service.name && x.url === service.url;

/** Who gets what is sent there. */
export function company(url: string) {
  const host = URL.canParse(url) ? new URL(url).hostname : url;
  return /(^|\.)deepseek\.com$/.test(host) ? "DeepSeek" : /(^|\.)aliyuncs\.com$/.test(host) ? t("key.aliyun") : host;
}

/** A service on this computer ("here") or in the local network. As app/src/Core/Near.cs. */
export function near(url: string) {
  const host = URL.canParse(url) ? new URL(url).hostname : "";
  if (/^(localhost|127(\.\d+){3}|\[::1\])$/.test(host)) return "here";
  return /^(10\.\d+|172\.(1[6-9]|2\d|3[01])|192\.168|169\.254)\.\d+\.\d+$|^\[(f[cd]..|fe[89ab].):/.test(host) ? "lan" : undefined;
}

/** What to know about a service close by. */
export function remarks(url: string, quick = false) {
  const at = near(url);
  return at && [at === "lan" && url.startsWith("http:") && t(quick ? "key.near.openQuick" : "key.near.open"), t("key.near.loads"), !quick && t("key.near.room")].filter(Boolean).join(t("common.gap"));
}

export const mainInUse = (model: { key: string | null; keys: MainModel[] }) => model.keys.find((k) => k.id === model.key);

/** Where the quick model is: without an address of its own, where the main one is. */
export const quickUrl = (quick: QuickModel, main?: MainModel) => quick.url || (main?.url ?? deepSeek.url);

/** What a test found out, in words. `bad` when the assistant would not work well with it. */
export interface Tested { ms: number; sees?: "yes" | "off" | "no"; tools?: boolean; thinks?: boolean }
export function verdict({ ms, sees, tools, thinks }: Tested) {
  const problems = [
    sees === "no" && t("key.test.blind"),
    sees === "off" && t("key.test.off"),
    tools === false && t("key.test.noTools"),
  ].filter(Boolean);
  const seconds = (ms / 1000).toFixed(1);
  const text = problems.length ? t("key.test.but", { seconds, problems: problems.join(t("common.gap")) })
    : t(sees ? "key.test.fineAll" : "key.test.fine", { seconds });
  return { bad: problems.length > 0, text: thinks ? text + t("common.gap") + t("key.test.thinks") : text };
}
