import { useSignal } from "@preact/signals";
import { useEffect, useRef } from "preact/hooks";
import { request } from "../link";
import { t } from "../text";
import { Button, Diff } from "../ui";
import { change, notice, type Offer, setReview } from "./data";
import { refocus } from "./parts";

/** Every change restoring would make, in place of the page, until the user saves or drops it. */
export function Review({ offer }: { offer: Offer }) {
  const top = useRef<HTMLHeadingElement>(null);
  useEffect(() => top.current?.focus(), []);
  return (
    <div class="m-review">
      <h2 ref={top} tabIndex={-1}>{t("memory.review.title")}</h2>
      <p class="m-lead">{t("memory.review.lead")}</p>
      {offer.files.map((f) => (
        <section key={f.path}>
          <header>
            <span class="tag">{t(`memory.ops.${f.op}`)}</span>
            <h3>{f.title || f.where}</h3>
          </header>
          <Diff lines={f.lines} />
        </section>
      ))}
    </div>
  );
}

export function ReviewBar({ page, offer }: { page: string; offer: Offer }) {
  const busy = useSignal(false);
  const save = async () => {
    if (busy.value) return;
    busy.value = true;
    const done = await change("memory.apply", { id: offer.id }, t("memory.conflict.apply"));
    busy.value = false;
    // Kept if it could not be written, to try again.
    if (done === null) return;
    setReview(page, null);
    if (done) notice.value = done.gone ? { text: t("memory.review.gone"), bad: true } : { text: t("common.saved") };
    refocus();
  };
  const drop = () => {
    void request("memory.discard", { id: offer.id });
    setReview(page, null);
    refocus();
  };
  return (
    <div class="m-bar">
      <span class="m-grow">{t("memory.review.count", { count: offer.files.length })}</span>
      <Button onClick={drop}>{t("common.discard")}</Button>
      <Button look="primary" onClick={() => void save()}>{t("common.save")}</Button>
    </div>
  );
}
