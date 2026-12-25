import { X } from "lucide-preact";
import { settings } from "../link";
import { t } from "../text";
import { example, go } from "../tour";
import { Button } from "../ui";
import { again, press } from "../ui/keys";
import "./hints";
import { draft, touring, unskip } from "./state";
import { hint, skipped } from "./tour";

/** The one of the first steps that happens in the bar, sending the example, and the way back to those skipped. */
export function Tour() {
  if (!touring.value) return null;
  if (skipped.value) {
    return (
      <section class="tour change" aria-label={t("tour.title")}>
        <p>{t("tour.skipped")}</p>
        <Button onClick={unskip}>{t("tour.goOn")}</Button>
        <Button look="quiet" icon={<X size={14} />} label={t("common.close")} onClick={() => (skipped.value = undefined)} />
      </section>
    );
  }
  return (
    <section class="tour change" aria-label={t("tour.title")}>
      <p>{draft.value === example.value ? t("tour.send") : t("tour.write")}</p>
      <Button look="quiet" onClick={() => go("off")}>{t("common.skip")}</Button>
    </section>
  );
}

/** One line about something the user meets for the first time. */
export function Hinted() {
  const h = hint.value;
  if (!h) return null;
  const { hotkey } = settings.value!;
  return (
    <section class="tour change" aria-label={t("bar.hints.title")}>
      <p>{t(`bar.hints.${h}`, { press: press(hotkey), again: again(hotkey) })}</p>
      <Button look="quiet" icon={<X size={14} />} label={t("bar.hints.close")} onClick={() => (hint.value = undefined)} />
    </section>
  );
}
