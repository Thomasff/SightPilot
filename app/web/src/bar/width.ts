import { signal } from "@preact/signals";
import { language } from "../text/language";

/** What the bar is there for right now. Its width follows from that alone, never from the text of the moment. */
export type Shape =
  /** Nothing to do: the microphone and a hint of the box. */
  | "small"
  /** At work: also what is being done, and the way to stop it. */
  | "work"
  /** Something is said, typed or explained. */
  | "open"
  /** There is something under it to read or to answer. */
  | "wide";

export const MOVE_MS = 200;   // --calm in tokens.css

/** How high the window has to stay while something in the bar moves to another height, in pixels of the page; 0 at rest. */
export const moving = signal(0);

/** In CSS pixels at scale 1. */
export const WIDTH: Record<Shape, number> = { small: 156, work: 288, open: 344, wide: 420 };

/** The same for the language in use. Why a task is paused takes more room in English, beside the button to go on. The
 * settings page draws its preview by it too. */
export const widthOf = (shape: Shape) => (shape === "open" && language.value === "en" ? 372 : WIDTH[shape]);

/** How wide the page is. The small bar belongs in its middle, and the widest has room to either side of that. */
export const ROOM = 2 * WIDTH.wide;
