import { effect, signal } from "@preact/signals";

export type Language = "zh-CN" | "en";

/** The one in use, as the core says. Until it does, the browser's. */
export const language = signal<Language>(navigator.language.startsWith("zh") ? "zh-CN" : "en");
effect(() => void (document.documentElement.lang = language.value));
