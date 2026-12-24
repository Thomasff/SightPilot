import { X } from "lucide-preact";
import { settings } from "../link";
import { EXAMPLE, go } from "../tour";
import { Button } from "../ui";
import { again, press } from "../ui/keys";
import "./hints";
import { draft, touring, unskip } from "./state";
import { hint, skipped, type Hint } from "./tour";

/** The one of the first steps that happens in the bar, sending the example, and the way back to those skipped. */
export function Tour() {
  if (!touring.value) return null;
  if (skipped.value) {
    return (
      <section class="tour change" aria-label="首次引导">
        <p>已跳过引导，以后可以在“设置 → 关于”里再看。</p>
        <Button onClick={unskip}>继续看</Button>
        <Button look="quiet" icon={<X size={14} />} label="关闭" onClick={() => (skipped.value = undefined)} />
      </section>
    );
  }
  return (
    <section class="tour change" aria-label="首次引导">
      <p>{draft.value === EXAMPLE ? "句子填好了，按回车发出。" : "写好要做的事，按回车发出。"}</p>
      <Button look="quiet" onClick={() => go("off")}>跳过</Button>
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
