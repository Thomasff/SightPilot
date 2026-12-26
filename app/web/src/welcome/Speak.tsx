import { useEffect, useState } from "preact/hooks";
import { mic, onEvent, request, send, settings, voiceModel } from "../link";
import { rich, t } from "../text";
import { Button, Progress } from "../ui";
import { holdText } from "../ui/keys";
import { allowMic, coming, download, standing } from "../voice";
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

/** In place of either while the model that understands speech is not there yet. */
export function Loading() {
  const { state, got, total, problem } = voiceModel.value!;
  const title = coming.value ? t("welcome.loading.title") : state === "failed" ? t("welcome.loading.failed") : t("welcome.loading.paused");
  return (
    <div class="words loading" key="loading">
      <h1 key={title}>{title}</h1>
      <p class="sub">{t("welcome.loading.about")}</p>
      <Progress at={got / total} still={state !== "downloading" || !!problem} />
      <p class={`note ${state === "failed" ? "bad" : ""}`} role="status">{standing()}</p>
      <div class="choices">
        {!coming.value && <Button look="primary" onClick={download}>{t(state === "failed" ? "common.retry" : "voice.goOn")}</Button>}
        <Button look="quiet" onClick={() => void go("say").then(() => send({ type: "host.bar" }))}>{t("welcome.loading.skip")}</Button>
      </div>
      {coming.value && <p class="note">{t("welcome.loading.later")}</p>}
    </div>
  );
}

/** Below either, once it turns out that Windows lets us hear nothing. */
const Denied = ({ next }: { next: () => void }) => (
  <div class="choices">
    <Button look="primary" onClick={() => void allowMic().catch(() => undefined)}>{t("welcome.denied.open")}</Button>
    <Button look="quiet" onClick={next}>{t("welcome.next")}</Button>
  </div>
);

/** Holding a key to talk. */
export function Hold() {
  const { hotkey, mic: { hold } } = settings.value!;
  const key = holdText(hold);
  const said = useSaid(true);
  const { state } = mic.value, denied = mic.value.denied && said === "nothing";
  const text = typeof said === "object" ? said.text : undefined;
  const how = state === "talking" ? t("welcome.hold.talking")
    : state === "recognizing" ? t("welcome.hold.recognizing")
    : text ? t("welcome.hold.done")
    : said === "short" ? t("welcome.hold.short")
    : denied ? t("welcome.denied.about")
    : said === "nothing" ? t("welcome.hold.nothing")
    : key ? t("welcome.hold.any") : t("welcome.hold.onBar");
  return (
    <div class={`words hold ${state === "talking" ? "down" : ""} ${text ? "called" : ""}`} key="hold">
      {text ? <h1 class={`quote ${text.length > 24 ? "long" : ""}`} key={text}>“{text}”</h1> : denied ? <h1 key="denied">{t("welcome.denied.title")}</h1> : <h1 key="how">{rich("welcome.hold.title", { key: key ? <Keys text={key} /> : t("welcome.hold.mic") })}</h1>}
      <p class="sub" role="status"><span key={how}>{how}</span></p>
      {hold.kind === "key" && hotkey.kind === "double" && !text && !denied && <p class="note">{t("welcome.hold.second", { key: hotkey.key })}</p>}
      {denied ? <Denied next={() => void go("listen")} /> : <Button look={text ? "primary" : "quiet"} class="next" onClick={() => void go("listen")}>{t("welcome.next")}</Button>}
    </div>
  );
}

/** Having it always listen, which the ball is the switch for. */
export function Listen() {
  const { enabled } = settings.value!.mic;
  const said = useSaid(false);
  const { state, by, draft, denied } = mic.value;
  const text = draft ? `${draft}…` : typeof said === "object" ? said.text : undefined;
  const [title, how] = !enabled ? [t("welcome.listen.off"), t("welcome.listen.offAbout")]
    : denied ? [t("welcome.denied.title"), t("welcome.denied.about")]
    : state === "failed" ? [t("welcome.listen.failed"), t("welcome.listen.failedAbout")]
    : state === "automuted" ? [t("welcome.listen.paused"), by ? t("welcome.listen.inUse", { by }) : t("welcome.listen.typing")]
    : [t("welcome.listen.on"), text ? t("welcome.listen.heard", { text }) : said === "nothing" ? t("welcome.listen.nothing") : state === "off" ? t("welcome.listen.opening") : t("welcome.listen.toOff")];
  const next = () => void go("say").then(() => send({ type: "host.bar" }));
  return (
    <div class={`words ${enabled ? "called" : ""}`} key="listen">
      <h1 key={title}>{title}</h1>
      <p class="sub" role="status"><span key={draft ? "draft" : how}>{how}</span></p>
      <p class="note">{t("welcome.listen.privacy")}</p>
      {/* The bar opens its box, with something to say in it. */}
      {denied ? <Denied next={next} /> : <Button look="primary" class="next" onClick={next}>{t("welcome.next")}</Button>}
    </div>
  );
}
