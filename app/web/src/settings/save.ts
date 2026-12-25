import { signal } from "@preact/signals";
import { request, settings } from "../link";
import type { Settings } from "../protocol";
import { t } from "../text";

type Deep<T> = T extends unknown[] ? T : T extends object ? { [K in keyof T]?: Deep<T[K]> } : T;
/** Merged in by the core. Colours, the position and the hotkey are replaced whole. */
export type Patch = { [K in Exclude<keyof Settings, "bar" | "hotkey" | "model">]?: Deep<Settings[K]> } & {
  hotkey?: Settings["hotkey"];
  bar?: Omit<{ [K in keyof Settings["bar"]]?: Deep<Settings["bar"][K]> }, "position"> & { position?: Settings["bar"]["position"] };
};

/** A function where going back depends on what else changed meanwhile. */
type Undo = Patch | (() => Patch);

/** What the last change came to, when there is something to say about it. */
export const notice = signal<{ text: string; bad?: boolean; undo?: Undo } | null>(null);

/** Sends one change. The controls show what the core says, so on failure they only have to be drawn again. */
export async function change(send: () => Promise<unknown>, done?: { text: string; undo?: Undo }) {
  try {
    await send();
    notice.value = done ?? null;
  } catch (e) {
    notice.value = { text: t("settings.notSaved", { message: (e as Error).message }), bad: true };
    settings.value = settings.value && { ...settings.value };
  }
}

export const save = (patch: Patch, done?: { text: string; undo?: Undo }) =>
  change(() => request("settings.set", { patch }), done);
