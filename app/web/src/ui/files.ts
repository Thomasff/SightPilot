import type { MarkdownIt } from "markdown-it";
import { request } from "../link";
import { tell } from "./hint";

// Files that a page names: anything with the full path in `data-path` opens on a click and has a menu on a right click,
// which the shell draws. Relative paths start from the nearest `data-workspace`.

const DRIVE = String.raw`(?:file:\/\/\/)?[A-Za-z]:[\\/]`;
const LINK = new RegExp(String.raw`\[((?:[^[\]\\\n]|\\.)+)\]\((?:<(${DRIVE}[^<>"|?*\n]*)>|(${DRIVE}(?:[^<>"|?*\n()]|\([^<>"|?*\n()]*\))*))\)`, "y");

const tidy = (path: string) => path.trim().replace(/^file:\/\/\//i, "").replaceAll("/", "\\");

/** [name](C:/folder/name.docx) becomes a link to the file. Spaces and backslashes are fine there, unlike in other Markdown.
 *  Links to anything else stay as they are written. */
export function fileLinks(md: MarkdownIt) {
  md.inline.ruler.before("link", "file", (state, silent) => {
    if (state.linkLevel > 0) return false;
    LINK.lastIndex = state.pos;
    const found = LINK.exec(state.src);
    if (!found || LINK.lastIndex > state.posMax) return false;
    const [all, name, inBrackets, bare] = found;
    const [from, end] = [state.pos, state.posMax];
    if (!silent) {
      const path = tidy(inBrackets ?? bare);
      state.push("file_open", "a", 1).attrs = [["role", "link"], ["tabindex", "0"], ["data-path", path], ["data-hint", path]];
      state.linkLevel++;
      [state.pos, state.posMax] = [from + 1, from + 1 + name.length];
      state.md.inline.tokenize(state);
      state.linkLevel--;
      state.push("file_close", "a", -1);
    }
    [state.pos, state.posMax] = [from + all.length, end];
    return true;
  });
}

/** For reading out: the names alone. */
export const withoutLinks = (text: string) => text.replace(new RegExp(LINK.source, "g"), "$1");

/** Without the part of a link that is still being written. */
export const withoutHalfLink = (text: string) => text.replace(/\[([^[\]\n]*)\]\((?:[^()\n]|\([^()\n]*\))*(?:\([^()\n]*)?$/, "$1");

const named = (e: Event) => (e.target as Element).closest<HTMLElement>("[data-path]");

async function ask(el: HTMLElement, work: Promise<unknown>) {
  try {
    await work;
  } catch (e) {
    tell(el, (e as Error).message);
  }
}

const open = (el: HTMLElement) => void ask(el, request("host.open-file", { path: el.dataset.path! }));

document.addEventListener("click", (e) => {
  const el = named(e);
  // Marking the text ends in a click too.
  if (el && getSelection()?.isCollapsed !== false) open(el);
});
document.addEventListener("keydown", (e) => {
  const el = named(e);
  if (!el || e.key !== "Enter") return;
  e.preventDefault();
  open(el);
});
document.addEventListener("contextmenu", (e) => {
  const el = named(e);
  if (!el) return;
  e.preventDefault();
  const workspace = el.closest<HTMLElement>("[data-workspace]")?.dataset.workspace;
  void ask(el, request("host.file-menu", { path: el.dataset.path!, workspace, x: e.clientX * devicePixelRatio, y: e.clientY * devicePixelRatio }));
});
