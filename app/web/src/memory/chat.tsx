import { signal, useSignal } from "@preact/signals";
import { ArrowUp, PanelRightClose, Square, SquarePen } from "lucide-preact";
import { useEffect, useRef } from "preact/hooks";
import { Log } from "../history";
import { request } from "../link";
import { type Key, t } from "../text";
import { Button, Marble } from "../ui";
import { changes, chatOn, chatOpen, notice, type PageId } from "./data";
import { refocus, Sure } from "./parts";

const IDEAS: Record<string, Key[]> = {
  prefs: ["memory.ideas.conflicts", "memory.ideas.merge"],
  flows: ["memory.ideas.flow", "memory.ideas.merge"],
  proposals: ["memory.ideas.worth"],
};
const APP_IDEAS: Key[] = ["memory.ideas.askLess", "memory.ideas.misheard", "memory.ideas.merge", "memory.ideas.outdated"];

/** What is being written, by page. Kept while the user looks at other pages or the chat is folded away. */
const texts = signal<Record<PageId, string>>({});
const write = (at: PageId, text: string) => (texts.value = { ...texts.value, [at]: text });

const failed = (e: Error) => (notice.value = { text: e.message, bad: true });

/** The conversation with the assistant about a page, beside it. */
export function Chat({ at }: { at: PageId }) {
  const { items, busy, error } = chatOn(at);
  const text = texts.value[at] ?? "";
  const made = changes.value.filter((c) => c.by === at).length;
  const box = useRef<HTMLElement>(null);
  /** The page whose conversation the user is asked about. */
  const sure = useSignal<PageId | null>(null);
  const focus = () => box.current?.querySelector("textarea")?.focus();
  useEffect(focus, []);

  const say = (words: string) => {
    if (busy || !words.trim()) return;
    request("memory.say", { page: at, text: words }).catch((e: Error) => (write(at, words), failed(e)));
    write(at, "");
    // Whatever the user was reading further up, the answer comes at the end.
    const log = box.current!.querySelector(".log");
    if (log) log.scrollTop = log.scrollHeight;
    focus();
  };
  const startOver = () => {
    void request("memory.new", { page: at });
    sure.value = null;
    focus();
  };
  return (
    <aside class="m-chat" ref={box} aria-label={t("memory.chat.title")}>
      <header>
        <h2>{t("memory.chat.title")}</h2>
        {items.length > 0 && <Button look="quiet" icon={<SquarePen size={15} />} label={t("common.newChat")} onClick={() => (made > 0 ? (sure.value = at) : startOver())} />}
        <Button look="quiet" icon={<PanelRightClose size={15} />} label={t("common.less")} onClick={() => ((chatOpen.value = false), refocus())} />
      </header>
      {sure.value === at && <Sure text={t("memory.chat.newTitle", { count: made })} yes={t("memory.chat.newYes")} no={t("common.cancel")} onYes={startOver} onNo={() => (sure.value = null)} />}
      {items.length > 0 ? <Log key={at} items={items} follow doing={busy && items.at(-1)!.kind !== "reply" ? t("memory.chat.thinking") : undefined} /> : (
        <div class="m-hello">
          <Marble size={44} />
          <p>{t("memory.chat.hello")}</p>
          {(IDEAS[at] ?? APP_IDEAS).map((i) => <button type="button" key={i} onClick={() => say(t(i))}>{t(i)}</button>)}
        </div>
      )}
      {error && !busy && (
        <div class="m-hint bad" role="alert">
          <span>{error}</span>
          <Button onClick={() => void request("memory.again", { page: at }).catch(failed)}>{t("common.again")}</Button>
        </div>
      )}
      <form onSubmit={(e) => (e.preventDefault(), say(text))}>
        <div class={busy ? "m-say busy" : "m-say"}>
          <i /><i />
          <textarea class="field" rows={1} value={text} aria-label={t("memory.chat.box")} placeholder={items.length > 0 ? t("memory.chat.more") : t("memory.chat.first")}
            onInput={(e) => write(at, e.currentTarget.value)}
            onKeyDown={(e) => {
              if (e.key !== "Enter" || e.shiftKey || e.isComposing) return;
              e.preventDefault();
              say(text);
            }} />
        </div>
        {busy ? <Button icon={<Square size={13} />} label={t("memory.chat.stop")} onClick={() => void request("memory.stop", { page: at })} />
          : <Button type="submit" look="primary" icon={<ArrowUp size={16} />} label={t("common.send")} disabled={!text.trim()} />}
      </form>
    </aside>
  );
}
