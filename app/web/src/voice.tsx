import { computed } from "@preact/signals";
import { useState } from "preact/hooks";
import { amount, gauge, progress } from "./download";
import { mic, onEvent, request, send, voiceModel } from "./link";
import { t } from "./text";
import { bytes } from "./text/format";
import { Button } from "./ui";

// The model that understands speech, which is only downloaded if the user wants to talk.

/** What is said can be understood. A core that says nothing of the model has it. */
export const hears = computed(() => !voiceModel.value || voiceModel.value.state === "ready");
/** It is on its way, so there is nothing to ask the user. */
export const coming = computed(() => ["downloading", "checking", "moving"].includes(voiceModel.value?.state ?? ""));
export const percent = computed(() => (voiceModel.value ? Math.floor((voiceModel.value.got / voiceModel.value.total) * 100) : 0));
/** What is still to come does not fit where it is to go. */
export const noRoom = computed(() => {
  const m = voiceModel.value;
  return !!m && ["missing", "failed"].includes(m.state) && m.free != null && m.free < m.total - m.got;
});

const meter = gauge();
onEvent((e) => {
  if (e.type === "voiceModel") meter.saw(e.state === "downloading" && !e.problem, e.got);
});

export const download = () => send({ type: "voiceModel.download" });

/** Where Windows can be told to let desktop programs use the microphone. Then it goes on by itself, unless it gave up. */
export function allowMic() {
  if (mic.peek().state === "failed" && !mic.peek().retrying) send({ type: "mic.restart" });
  return request("host.open", { url: "ms-settings:privacy-microphone" });
}

/** How it stands with it, in a line. */
export function standing() {
  const { state, got, total, problem } = voiceModel.value!;
  switch (state) {
    case "ready": return t("voice.ready", { size: bytes(total) });
    case "checking": return t("voice.checking");
    case "moving": return t("voice.moving", { progress: amount(got, total) });
    case "failed": return problem ?? t("voice.failed");
    case "downloading": return problem ? `${amount(got, total)} · ${problem}` : t("voice.downloading", { progress: progress(got, total, meter.speed.value) });
    default: return problem ?? (got > 0 ? t("voice.paused", { progress: amount(got, total) }) : t("voice.missing", { size: bytes(total) }));
  }
}

/** Where it goes, to be chosen before it is downloaded as well as later. */
export function Where() {
  const { folder, free, state } = voiceModel.value!;
  const [problem, setProblem] = useState("");
  const change = async () => {
    setProblem("");
    try {
      const to = await request("host.pick-folder", {});
      if (to) await request("voiceModel.place", { folder: to });
    } catch (e) {
      setProblem((e as Error).message);
    }
  };
  if (!folder) return null;
  const bad = problem || (noRoom.value ? t("voice.noRoom", { size: bytes(free!) }) : "");
  return (
    <div class="where">
      <div>
        <span class="path" data-hint={folder}>{folder}</span>
        <small role="status" class={bad ? "bad" : ""}>{bad || (free != null ? t("voice.free", { size: bytes(free) }) : "")}</small>
      </div>
      <Button disabled={state === "moving" || state === "checking"} onClick={() => void change()}>{t("voice.change")}</Button>
    </div>
  );
}
