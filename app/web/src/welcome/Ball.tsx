import { Mic, MicOff } from "lucide-preact";
import { useEffect, useRef } from "preact/hooks";
import { mic, onEvent, request, send, settings } from "../link";
import { t } from "../text";
import { Flow } from "../ui/Flow";
import { allowMic } from "../voice";

/** The ball of light everything takes place below. The light around it answers to the user's voice; where they choose
 *  whether it always listens, it is the microphone itself, and looks like the one in the bar. */
export function Ball() {
  const { tour, mic: { enabled } } = settings.value!;
  const { state } = mic.value;
  const el = useRef<HTMLDivElement>(null);
  useEffect(() => onEvent((e) => {
    if (e.type === "mic.level") el.current!.style.setProperty("--level", e.level.toFixed(3));
  }), []);
  const choosing = tour === "listen";
  const deaf = !enabled || state === "failed" || state === "automuted";
  const look = [choosing && "mic", choosing && !deaf && "on", (state === "talking" || ((choosing || tour === "do") && state === "hearing")) && state].filter(Boolean).join(" ");
  return (
    <div ref={el} class={`ball ${look}`}>
      <i class="glow" /><i class="halo" />
      <div class="orb"><i /><i /><i /><b />{choosing && <Flow on={!deaf && (state === "hearing" || state === "talking")} />}</div>
      {choosing && (
        <button type="button" class="face" aria-label={t("welcome.listen.label")} aria-pressed={enabled} onClick={click}>
          <MicOff size={76} strokeWidth={1.4} /><Mic size={76} strokeWidth={1.4} />
        </button>
      )}
    </div>
  );
}

/** As on the microphone in the bar. */
function click() {
  const { state, denied } = mic.peek();
  if (denied) void allowMic().catch(() => undefined);
  else if (state === "failed") send({ type: "mic.restart" });
  else if (state === "automuted") send({ type: "mic.anyway" });
  else void request("settings.set", { patch: { mic: { enabled: !settings.peek()!.mic.enabled } } }).catch(() => undefined);
}
