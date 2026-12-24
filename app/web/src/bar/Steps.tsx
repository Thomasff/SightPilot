import { X } from "lucide-preact";
import { send, settings, status } from "../link";
import { Button } from "../ui";
import { again, holdText, keyText, press } from "../ui/keys";
import "./hints";
import { draft, hasDraft, setDraft, shrink, touring, typing } from "./state";
import { changed, EXAMPLE, go, hint, LESSON, sooner, taught, type Hint } from "./tour";

/** The first steps with the assistant, told while it does a real task. */
export function Tour() {
  const at = touring.value;
  return at === "say" ? <Say /> : at === "change" ? <Change /> : at === "end" ? <End /> : null;
}

function skip() {
  if (draft.peek() === EXAMPLE) setDraft("");
  go("off");
}

function Say() {
  const { mic } = settings.value!;
  const hold = holdText(mic.hold);
  return (
    <section class="tour say" aria-label="首次引导">
      <p>{draft.value === EXAMPLE ? "句子填好了，按回车发出。" : "写好要做的事，按回车发出。"}平时有三种说法，随时能换：</p>
      <dl>
        <dt>打字</dt><dd>写在这里，按回车</dd>
        <dt>按住说</dt><dd>按住{hold ? `${hold} ` : "左边的麦克风"}说，松开变成文字，看过再发</dd>
        <dt>一直听</dt><dd>{mic.enabled ? "正开着，点一下别处就能直接说。点左边的麦克风关掉" : "点一下左边的麦克风，直接说。再点就关掉"}</dd>
      </dl>
      <div class="options"><Button look="quiet" onClick={skip}>跳过</Button></div>
    </section>
  );
}

function Change() {
  const { mic, hotkey } = settings.value!;
  const number = sooner(5);   // it goes on while the user reads this
  const how = typing.value ? (hasDraft.value ? "它停下来等你了，按回车发出。" : "它停下来等你了，写下要改的，按回车。")
    : mic.enabled ? `不用等它做完，想改就直接说${number ? `“加到 ${number} 就行”` : "出来"}。`
    : `不用等它做完，随时可以改主意。${again(hotkey)} ${keyText(hotkey)} 试试。`;
  return (
    <section class="tour change" aria-label="首次引导">
      <p>{how}</p>
      <Button look="quiet" onClick={skip}>跳过</Button>
    </section>
  );
}

function End() {
  const { hotkey } = settings.value!;
  const { outcome } = status.value;
  const next = (text: string) => {
    taught.value = text === LESSON;
    if (text === EXAMPLE) send({ type: "conversation.new" });
    send({ type: "say", text });
  };
  return (
    <section class="tour end" aria-label="首次引导">
      <p>{outcome === "failed" ? "这次没做成，平时就是这么用。" : "就这么用。"}还有三件事：</p>
      <ul>
        <li>你一动键盘或点鼠标，它就先停手让你。</li>
        <li>连按两下 Esc，它马上停下。</li>
        <li>它会一直留在这里。{press(hotkey)} 打开输入框，{again(hotkey)}就收起。</li>
      </ul>
      <p>其他不用记，想知道什么直接问它。</p>
      <div class="options">
        {!changed.value && !taught.value && <Button onClick={() => next(EXAMPLE)}>再来一次，试试插话</Button>}
        {!taught.value && outcome === "ok" && <Button onClick={() => next(LESSON)}>让它教我一步</Button>}
        <Button look="primary" onClick={() => {
          go("off", ["stay"]);
          // The first real task should not begin with the example.
          send({ type: "conversation.new" });
          shrink();
        }}>知道了</Button>
      </div>
    </section>
  );
}

const HINTS: Record<Exclude<Hint, "stay">, string> = {
  confirm: "这类事它都会先问你。想让它以后别碰，或多问一些，直接告诉它就行，比如“以后不许点发送”。",
  away: "你在用别的窗口时它不会抢。点“现在用”，或切回去，它就接着做。",
  files: "改过的都能撤回，保留 30 天。",
  jobs: "它在后台做，你可以接着用电脑。",
  talk: "说的话先放进输入框，改好再按回车发出。",
};

/** One line about something the user meets for the first time. */
export function Hinted() {
  const h = hint.value;
  if (!h) return null;
  const { hotkey } = settings.value!;
  return (
    <section class="tour change" aria-label="提示">
      <p>{h === "stay" ? `它会一直留在这里。${press(hotkey)} 打开输入框，${again(hotkey)}就收起。` : HINTS[h]}</p>
      <Button look="quiet" icon={<X size={14} />} label="收起提示" onClick={() => (hint.value = undefined)} />
    </section>
  );
}
