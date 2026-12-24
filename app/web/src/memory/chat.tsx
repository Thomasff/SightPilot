import { signal, useSignal } from "@preact/signals";
import { ArrowUp, PanelRightClose, Square, SquarePen } from "lucide-preact";
import { useEffect, useRef } from "preact/hooks";
import { Log } from "../history";
import { request } from "../link";
import { Button, Marble } from "../ui";
import { changes, chatOn, chatOpen, notice, type PageId } from "./data";
import { refocus, Sure } from "./parts";

const IDEAS: Record<string, string[]> = {
  prefs: ["有没有互相矛盾的规则", "合并重复的内容"],
  flows: ["把刚才的操作整理成流程", "合并重复的内容"],
  proposals: ["这几条值得记吗"],
};
const APP_IDEAS = ["老是问我，能少问一点吗", "有个名字语音老是听错", "合并重复的内容", "删掉过时的内容"];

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
    <aside class="m-chat" ref={box} aria-label="和助手讨论">
      <header>
        <h2>和助手讨论</h2>
        {items.length > 0 && <Button look="quiet" icon={<SquarePen size={15} />} label="新对话" onClick={() => (made > 0 ? (sure.value = at) : startOver())} />}
        <Button look="quiet" icon={<PanelRightClose size={15} />} label="收起" onClick={() => ((chatOpen.value = false), refocus())} />
      </header>
      {sure.value === at && <Sure text={`开始新对话会放弃这个对话里没保存的 ${made} 处改动。`} yes="放弃并开始" no="取消" onYes={startOver} onNo={() => (sure.value = null)} />}
      {items.length > 0 ? <Log key={at} items={items} follow doing={busy && items.at(-1)!.kind !== "reply" ? "思考中…" : undefined} /> : (
        <div class="m-hello">
          <Marble size={44} />
          <p>可以问某个做法是从哪来的，商量该怎么定，或直接让它改。改动会先标在左边，你保存后才生效。</p>
          {(IDEAS[at] ?? APP_IDEAS).map((i) => <button type="button" key={i} onClick={() => say(i)}>{i}</button>)}
        </div>
      )}
      {error && !busy && (
        <div class="m-hint bad" role="alert">
          <span>{error}</span>
          <Button onClick={() => void request("memory.again", { page: at }).catch(failed)}>再试一次</Button>
        </div>
      )}
      <form onSubmit={(e) => (e.preventDefault(), say(text))}>
        <div class={busy ? "m-say busy" : "m-say"}>
          <i /><i />
          <textarea class="field" rows={1} value={text} aria-label="对助手说" placeholder={items.length > 0 ? "继续说…" : "问一问，或说说想怎么改…"}
            onInput={(e) => write(at, e.currentTarget.value)}
            onKeyDown={(e) => {
              if (e.key !== "Enter" || e.shiftKey || e.isComposing) return;
              e.preventDefault();
              say(text);
            }} />
        </div>
        {busy ? <Button icon={<Square size={13} />} label="停下" onClick={() => void request("memory.stop", { page: at })} />
          : <Button type="submit" look="primary" icon={<ArrowUp size={16} />} label="发送" disabled={!text.trim()} />}
      </form>
    </aside>
  );
}
