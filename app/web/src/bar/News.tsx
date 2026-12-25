import { X } from "lucide-preact";
import { send, settings, update, updates, voiceModel } from "../link";
import { t } from "../text";
import { bytes } from "../text/format";
import { Button } from "../ui";
import { holdText } from "../ui/keys";
import { useSeconds } from "../ui/seconds";
import { download, noRoom, standing, Where } from "../voice";
import { dropNews, explaining, news } from "./state";

/** The user wants to talk, and the model that understands speech is not there. */
export function Lacking() {
  const { state, got, total, problem } = voiceModel.value!;
  return (
    <section class="question lacking">
      <p>{state === "moving" ? standing() : problem ?? t("voice.ask", { size: bytes(total) })}</p>
      <Where />
      <div class="options">
        <Button look="primary" disabled={noRoom.value || state === "moving"} onClick={download}>{t(got > 0 ? "voice.goOn" : "voice.download")}</Button>
        <Button onClick={() => (explaining.value = false)}>{t("voice.notNow")}</Button>
      </div>
    </section>
  );
}

/** One line about the program itself: it is about to be replaced by a newer version, that is done, or the user can talk now. */
export function News() {
  const seconds = useSeconds(update.value?.until);
  const what = news.value;
  if (!what) return null;
  const key = holdText(settings.value!.mic.hold);
  return (
    <section class="tour change" role="status">
      <p>{what === "update" ? t("bar.news.update", { seconds: seconds ?? 0 })
        : what === "updated" ? t("bar.news.updated", { version: updates.value!.version })
        : key ? t("bar.news.voice", { key }) : t("bar.news.voiceOnBar")}</p>
      {what === "update" ? <Button onClick={() => send({ type: "update.cancel" })}>{t("common.cancel")}</Button>
        : <Button look="quiet" icon={<X size={14} />} label={t("common.close")} onClick={dropNews} />}
    </section>
  );
}
