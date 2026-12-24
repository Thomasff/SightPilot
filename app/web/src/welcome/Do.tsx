import type { ComponentChildren } from "preact";
import { effect, signal } from "@preact/signals";
import { useEffect, useState } from "preact/hooks";
import { send, settings, status } from "../link";
import { changed, EXAMPLE, go, LESSON, since, sooner, tour } from "../tour";
import { Button } from "../ui";
import { keyText } from "../ui/keys";
import { Know } from "./Know";
import { Keys, Skip } from "./parts";

const LEARNT_MS = 3500;
const TOUCHED_MS = 700;   // the first press of the hotkey is a touch too

/** How far they are. It stays when the user skips the rest, who may go on with it.
 *  before: the task there was as they asked to be taught; know: which of the things to know is told. */
const place = signal<{ at: "task" | "know" | "start"; before?: { endedAt?: number }; know: number }>({ at: "task", know: 0 });
effect(() => {
  if (["try", "hold", "listen", "say"].includes(tour.value)) place.value = { at: "task", know: 0 };
});
const to = (change: Partial<typeof place.value>) => (place.value = { ...place.peek(), ...change });

/** The first task, which is really done in another window beside this one. Here stands what the user can do meanwhile, and
 *  then what else there is to know. */
export function Do() {
  const { phase, pause, endedAt, outcome } = status.value;
  const over = phase === "idle" || phase === "done";
  const { at, before, know } = place.value;
  const ended = !!before && over && endedAt !== before.endedAt;   // not startedAt: right after a task the core goes on with that one
  // It may find nothing to teach, or fail; then the user decides what comes next.
  const taught = ended && outcome === "ok" && since.value.some((i) => i.kind === "step" && i.at > (before.endedAt ?? 0) && i.text.startsWith("等"));
  const onward = taught || (ended && outcome === "stopped");
  useEffect(() => {
    if (!onward || at !== "task") return;
    const timer = setTimeout(() => to({ at: "know" }), taught ? LEARNT_MS : 0);
    return () => clearTimeout(timer);
  }, [onward]);
  const teach = () => (to({ before: { endedAt } }), send({ type: "say", text: LESSON }));

  if (at === "start") return <Start />;
  return (
    <>
      {at === "know" ? <Know at={know} onGo={(know) => to({ know })} onDone={() => to({ at: "start" })} />
        : taught ? <Told key="learnt" lit h="就是这样" sub="想学别的软件，也可以这么说。" />
        : ended ? <Missed onLesson={teach} onNext={() => to({ at: "know" })} />
        : phase === "asking" || phase === "error" ? <Told key="asks" h="我在等你" sub="看一下状态条。" />
        : phase === "paused" && pause?.why === "away" ? <Away app={pause.app!} />
        : before ? <Told key="lesson" h="点我圈出来的地方" sub="你点了，我就圈下一处，不用告诉我。" />
        : over ? <Offer onLesson={teach} onNext={() => to({ at: "know" })} />
        : <Going />}
      <Skip key="skip" onClick={() => go("off")} />
    </>
  );
}

function Told(p: { h: ComponentChildren; sub: ComponentChildren; lit?: boolean; look?: string }) {
  return (
    <div class={`words ${p.lit ? "called" : ""} ${p.look ?? ""}`}>
      <h1>{p.h}</h1>
      <p class="sub" role="status">{p.sub}</p>
    </div>
  );
}

/** The user is in another window, which the assistant leaves to them. */
function Away(p: { app: string }) {
  return (
    <div class="words" key="away">
      <h1>你去了别的窗口</h1>
      <p class="sub" role="status">我不会抢。切回{p.app}，或点“接着做”，我就继续。</p>
      <div class="choices"><Button look="primary" onClick={() => send({ type: "resume" })}>接着做</Button></div>
    </div>
  );
}

function Going() {
  const { phase, pause, task } = status.value;
  const { mic, hotkey } = settings.value!;
  const touched = phase === "paused" && (pause?.why ?? "touched") === "touched";
  const [rested, setRested] = useState(false);
  useEffect(() => {
    if (!touched) return;
    const timer = setTimeout(() => setRested(true), TOUCHED_MS);
    return () => (clearTimeout(timer), setRested(false));
  }, [touched]);
  const number = sooner(5);   // it goes on while the user reads this
  if (phase === "paused" && pause?.why === "typing") {
    const ready = !mic.enabled && !changed.value && sooner(2);   // as suggest() in bar/state.ts
    return <Told key="typing" lit h={<>按 <kbd>回车</kbd> 发出</>} sub={ready ? `我停下来等你了。“加到 ${ready} 就行”已经填好，也可以改成别的。` : "我停下来等你了。写下要改的，发出后我就按新的做。"} />;
  }
  if (touched && rested) return <Told key="touched" lit h="你一动，我就停手" sub="你停一会儿，我自己接着做。" />;
  if (changed.value) return <Told key="changed" lit h="听到了，按新的做" sub="不用从头说，也不用等我做完。" />;
  if (since.value.length === 0) return <Told key="begins" h="我开始做了" sub={task === EXAMPLE ? "先打开计算器。" : "你在旁边看着就行。"} />;
  const twice = hotkey.kind === "double";
  return mic.enabled
    ? <Told key="goes" look="now" h={<span>想改就直接说</span>} sub={`不用等我做完。${number ? `比如“加到 ${number} 就行”。` : ""}`} />
    : <Told key="goes" look={`now ${twice ? "twice" : ""}`} h={<><span>{twice ? "双击" : "按"}</span> <Keys text={keyText(hotkey)} /> <span>改主意</span></>} sub="不用等我做完，现在就试试。" />;
}

/** The task is over: a step to be taught, or on to the rest. */
function Offer(p: { onLesson: () => void; onNext: () => void }) {
  const failed = status.value.outcome === "failed";
  const again = () => {
    send({ type: "conversation.new" });
    send({ type: "say", text: EXAMPLE });
  };
  return (
    <div class="words" key="offer">
      <h1>{failed ? "这次没做成" : "我也能教你"}</h1>
      <p class="sub">{failed ? "可以再试一次，也可以接着往下看。" : "想自己学会，就让我圈出来，你来点。"}</p>
      <div class="choices">
        {failed ? <Button look="primary" onClick={again}>再试一次</Button> : <Button look="primary" onClick={p.onLesson}>教我一步</Button>}
        <Button look="quiet" onClick={p.onNext}>下一步</Button>
      </div>
      {!failed && !changed.value && <p class="late now">刚才没来得及改主意？<Button onClick={again}>再做一遍</Button></p>}
    </div>
  );
}

/** The lesson ended without the user having had anything to click. */
function Missed(p: { onLesson: () => void; onNext: () => void }) {
  return (
    <div class="words" key="missed">
      <h1>刚才没教成</h1>
      <p class="sub">可以再教一次，也可以接着往下看。</p>
      <div class="choices">
        <Button look="primary" onClick={p.onLesson}>再教一次</Button>
        <Button look="quiet" onClick={p.onNext}>下一步</Button>
      </div>
    </div>
  );
}

const IDEAS = [
  ["看网页", "用三句话说说这页讲了什么"],
  ["做表格", "按金额从大到小排，再加一行合计"],
  ["找文件", "看看下载文件夹里什么最占地方，先别删"],
  ["改设置", "把电脑换成深色模式"],
  ["学软件", "教我在 PPT 里给标题加动画，我自己点"],
];

function Start() {
  return (
    <div class="words ideas" key="start">
      <h1>开始探索吧</h1>
      <p class="sub">想做什么，说一句就行。比如：</p>
      <ul>{IDEAS.map(([at, say]) => <li key={at}><span>{at}</span><q>{say}</q></li>)}</ul>
      <Button look="primary" class="next" onClick={() => go("off", ["stay"])}>开始使用</Button>
      <p class="note">忘了怎么用，直接问我。</p>
    </div>
  );
}
