import { useSignal } from "@preact/signals";
import { useEffect, useRef } from "preact/hooks";
import { request } from "../link";
import { Button, Diff } from "../ui";
import { change, notice, type Offer, setReview } from "./data";
import { refocus } from "./parts";

export const OPS = { add: "新增", edit: "修改", delete: "删除" };

/** Every change restoring would make, in place of the page, until the user saves or drops it. */
export function Review({ offer }: { offer: Offer }) {
  const top = useRef<HTMLHeadingElement>(null);
  useEffect(() => top.current?.focus(), []);
  return (
    <div class="m-review">
      <h2 ref={top} tabIndex={-1}>恢复预装内容</h2>
      <p class="m-lead">自带的内容会回到原样，被删掉的会补回来。你和助手后来加的内容不动。</p>
      {offer.files.map((f) => (
        <section key={f.path}>
          <header>
            <span class="tag">{OPS[f.op]}</span>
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
    const done = await change("memory.apply", { id: offer.id }, "这期间有内容在别处被改过，所以什么都没有保存。请重新来一次。");
    busy.value = false;
    // Kept if it could not be written, to try again.
    if (!done && notice.value?.text.startsWith("没有保存")) return;
    setReview(page, null);
    if (done) notice.value = { text: "已保存。" };
    refocus();
  };
  const drop = () => {
    void request("memory.discard", { id: offer.id });
    setReview(page, null);
    refocus();
  };
  return (
    <div class="m-bar">
      <span class="m-grow">共 {offer.files.length} 处改动，保存后才生效</span>
      <Button onClick={drop}>放弃</Button>
      <Button look="primary" onClick={() => void save()}>保存</Button>
    </div>
  );
}
