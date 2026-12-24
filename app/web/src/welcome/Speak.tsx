import { useEffect, useState } from "preact/hooks";
import { mic, onEvent, request, send, settings } from "../link";
import { Button } from "../ui";
import { holdText } from "../ui/keys";
import { Keys } from "./parts";

// Two screens on which the user tries how to say something. What they say is only shown, see `trying` in mic.py.

/** What became of the last words: themselves, "nothing" when none were made out, "short" when the key was let go at once. */
type Said = { text: string } | "nothing" | "short" | undefined;

/** @param held only what was said while holding, which stays; else anything, for a moment */
function useSaid(held: boolean): Said {
  const [said, setSaid] = useState<Said>();
  useEffect(() => {
    let was = mic.peek().state;
    return onEvent((e) => {
      if (e.type === "mic.text") setSaid({ text: e.text });
      else if (e.type === "host.talk" && !e.on) setSaid("short");
      else if (e.type === "mic") {
        const { state, heard, unclear } = e.mic;
        const before = was;
        was = state;
        if (state === "talking") setSaid(undefined);
        else if (before === "talking" && state !== "recognizing" && !unclear) setSaid("short");
        else if (held && before !== "talking" && before !== "recognizing" && settings.peek()!.mic.enabled) return;
        else if (heard) setSaid({ text: heard });
        else if (unclear) setSaid("nothing");
        else if (state === "hearing") setSaid(undefined);
      }
    });
  }, []);
  useEffect(() => {
    if (held || !said) return;
    const timer = setTimeout(() => setSaid(undefined), 3000);
    return () => clearTimeout(timer);
  }, [said]);
  return said;
}

const go = (tour: "listen" | "say") => request("settings.set", { patch: { tour } }).catch(() => undefined);

/** Holding a key to talk. */
export function Hold() {
  const key = holdText(settings.value!.mic.hold);
  const said = useSaid(true);
  const { state } = mic.value;
  const text = typeof said === "object" ? said.text : undefined;
  const how = state === "talking" ? "在听，说完松开。"
    : state === "recognizing" ? "正在转成文字…"
    : text ? "平时说的话先放进状态条，看过再按回车发出。"
    : said === "short" ? "按久一点，说完再松开。"
    : said === "nothing" ? "没听到声音。检查一下麦克风，再按住试一次。"
    : key ? "随便说一句，说完松开。" : "按住状态条最左边的麦克风，随便说一句，说完松开。";
  return (
    <div class={`words hold ${state === "talking" ? "down" : ""} ${text ? "called" : ""}`} key="hold">
      {text ? <h1 class={`quote ${text.length > 24 ? "long" : ""}`} key={text}>“{text}”</h1> : <h1 key="how">按住 {key ? <Keys text={key} /> : "麦克风"} 说话</h1>}
      <p class="sub" role="status"><span key={how}>{how}</span></p>
      <Button look={text ? "primary" : "quiet"} class="next" onClick={() => void go("listen")}>下一步</Button>
    </div>
  );
}

/** Having it always listen, which the ball is the switch for. */
export function Listen() {
  const { enabled } = settings.value!.mic;
  const said = useSaid(false);
  const { state, by, draft } = mic.value;
  const text = draft ? `${draft}…` : typeof said === "object" ? said.text : undefined;
  const [title, how] = !enabled ? ["点麦克风，一直听", "打开后不用按键，直接说。现在关着，我听不到。"]
    : state === "failed" ? ["麦克风出错了", "检查一下麦克风，再点一下重试。也可以先到下一步。"]
    : state === "automuted" ? ["先不听", by ? `“${by}”正在用麦克风。它停下后我接着听，点一下就现在听。` : "状态条里有字时先不听。"]
    : ["正在听，直接说", text ? `听到了：“${text}”` : said === "nothing" ? "没听清，再说一遍。" : state === "off" ? "正在打开麦克风…" : "再点一下就关掉。"];
  return (
    <div class={`words ${enabled ? "called" : ""}`} key="listen">
      <h1 key={title}>{title}</h1>
      <p class="sub" role="status"><span key={draft ? "draft" : how}>{how}</span></p>
      <p class="note">录音只在这台电脑上转成文字。文字会发到云端，旁人的话也可能包含在内。</p>
      {/* The bar opens its box, with something to say in it. */}
      <Button look="primary" class="next" onClick={() => void go("say").then(() => send({ type: "host.bar" }))}>下一步</Button>
    </div>
  );
}
