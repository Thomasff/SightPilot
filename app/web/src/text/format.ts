import { language } from "./language";

// How names, times and numbers are written in each language.

/** Between Chinese characters: Latin letters stand apart from them. */
export const spaced = (name: string) => (/^[\x20-\x7e]+$/.test(name) ? ` ${name} ` : name);

/** Before Chinese characters. */
export const named = (name: string) => (/[a-z0-9]$/i.test(name) ? name + " " : name);

/** Any of these, for a sentence. */
export const either = (words: string[]) => EITHER[language.value](words);
const EITHER = {
  "zh-CN": (words: string[]) => words.join("、"),
  en: (words: string[]) => new Intl.ListFormat("en", { type: "disjunction" }).format(words),
};

/** The time of day. */
export const clock = (at: Date) => at.toLocaleTimeString(language.value, { hour: language.value === "en" ? "numeric" : "2-digit", minute: "2-digit" });
export const date = (at: Date, how: Intl.DateTimeFormatOptions) => at.toLocaleString(language.value, how);
/** For a date inside a sentence: 12 月 22 日. */
export const apart = (date: string) => date.replace(/\d(?=[年月日])|[年月](?=\d)/g, "$& ");

export const count = (n: number) => n.toLocaleString(language.value);

/** 3,100 as it is, larger ones shortened: 12.4 万, 124K. */
export const amount = (n: number) => (n < 10000 ? count(n) : SHORT[language.value](n));
const SHORT = {
  "zh-CN": (n: number) => {
    const wan = Math.round(n / 1000) / 10;
    return wan < 10000 ? `${wan.toFixed(1)} 万` : `${(n / 1e8).toFixed(2)} 亿`;
  },
  en: (n: number) => n.toLocaleString("en", { notation: "compact", maximumFractionDigits: 1 }),
};

/** 320 MB, 1.5 GB, as the shops count them. */
export function bytes(n: number) {
  if (n < 1e6) return `${Math.round(n / 1e3)} KB`;
  if (n < 1e7) return `${(n / 1e6).toFixed(1)} MB`;
  if (n < 9.995e8) return `${Math.round(n / 1e6)} MB`;
  return `${n < 1e10 ? Math.round(n / 1e8) / 10 : Math.round(n / 1e9)} GB`;
}
