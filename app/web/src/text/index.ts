import i18next from "i18next";
import type { ComponentChildren } from "preact";
import en from "./en.json";
import { named, spaced } from "./format";
import { language } from "./language";
import zh from "./zh-CN.json";

// Every word the pages say themselves, one file for each language, with the same keys in both. English has two for what
// is counted, "key_one" and "key_other". What the core sends is shown as it comes.

export { language, type Language } from "./language";

i18next.init({
  resources: { "zh-CN": { translation: zh }, en: { translation: en } },
  lng: "zh-CN",
  fallbackLng: false,
  returnEmptyString: true,   // Chinese has nothing between sentences
  initAsync: false,
  interpolation: { escapeValue: false },   // Preact does that
});
// For {{name, spaced}} and {{name, named}}.
i18next.services.formatter!.add("spaced", spaced);
i18next.services.formatter!.add("named", named);

const each = { "zh-CN": i18next.getFixedT("zh-CN"), en: i18next.getFixedT("en") };

type Keys<T, Before extends string = ""> = { [K in keyof T & string]: T[K] extends string ? `${Before}${K}` : Keys<T[K], `${Before}${K}.`> }[keyof T & string];
export type Key = Keys<typeof zh>;

/** A text by its key, with values for its {{names}}. Call it while drawing, not once for all: whoever draws with it is
 * drawn again when the language changes. */
export const t = (key: Key, values: Record<string, string | number> = {}): string => each[language.value](key, values);

/** The same with elements among the values. */
export const rich = (key: Key, values: Record<string, ComponentChildren>): ComponentChildren => {
  const held: Record<string, string | number> = {};
  for (const [name, v] of Object.entries(values)) held[name] = typeof v === "string" || typeof v === "number" ? v : `\0${name}\0`;
  return each[language.value](key, held).split("\0").map((s, i) => (i % 2 ? values[s] : s));
};
