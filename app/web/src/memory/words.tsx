import { useSignal } from "@preact/signals";
import { Pencil } from "lucide-preact";
import { useEffect, useRef } from "preact/hooks";
import { Button } from "../ui";
import { ChangeRow } from "./changes";
import { change, changes, type Draft, draftsOn, notice, type PageData, setDraft } from "./data";
import { Empty, onSave, refocus, Section, spaced, Sure } from "./parts";

type WordsDraft = Extract<Draft, { kind: "words" }>;

const listed = (text: string) => text.split("\n").map((w) => w.trim()).filter(Boolean);

/** Names and terms for the speech recognizer, one a line. */
export function Words({ data: d }: { data: PageData }) {
  const key = `words:${d.page}`;
  const app = d.page.startsWith("app:");
  const draft = draftsOn(d.page).find(([, x]) => x.kind === "words")?.[1] as WordsDraft | undefined;
  const wanted = changes.value.find((c) => c.kind === "words" && c.page === d.page);
  const now = (d.words ?? []).join("\n");
  const unused = new Set(d.wordsUnused);
  const can = !app || d.canAdd || !!now;
  return (
    <Section title="常用词" about="语音会照着写对，只在这台电脑上用"
      action={can && !d.wordsBad && !draft && !wanted && (
        <Button look="quiet" icon={<Pencil size={14} />} onClick={() => setDraft(key, { page: d.page, kind: "words", text: now, was: now })}>编辑</Button>
      )}>
      {d.wordsBad ? <div class="m-hint bad"><span>{d.wordsBad}。</span></div> : (
        <>
          {draft && <div class="m-list"><Editor name={key} draft={draft} data={d} now={now} /></div>}
          {wanted ? <ul class="m-list"><ChangeRow change={wanted} title="常用词" /></ul>
            : draft ? null : now ? (
              <div class="m-list m-doc">
                <ul class="m-vocab">{d.words!.map((w) => <li key={w} class={unused.has(w) ? "tag off" : "tag"}>{w}</li>)}</ul>
                {unused.size > 0 && <p class="m-hint warn">划掉的 {unused.size} 个做任务时用不上：{app ? "和“通用偏好”里的加起来，" : ""}最多用 20 个、200 字，排在前面的优先。</p>}
              </div>
            ) : (
              <Empty>{!can ? "让助手在这个软件里做过一次任务后，就可以在这里添加。"
                : app ? `还没有。说话时常提到、又容易听错的名字可以写在这里，例如${spaced(d.name)}里的联系人、群名、文件名。`
                  : "还没有。不管用哪个软件都会说到、又容易听错的名字可以写在这里，例如人名、公司名、产品名。"}</Empty>
            )}
        </>
      )}
    </Section>
  );
}

function Editor({ name, draft: d, data, now }: { name: string; draft: WordsDraft; data: PageData; now: string }) {
  const sure = useSignal(false);
  const busy = useSignal(false);
  const box = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const area = box.current!.querySelector("textarea")!;
    area.focus({ preventScroll: true });
    area.setSelectionRange(area.value.length, area.value.length);
    box.current!.scrollIntoView({ block: "nearest" });
  }, []);
  const same = listed(d.text).join("\n") === d.was;
  const save = async () => {
    if (busy.value) return;
    busy.value = true;
    const done = await change("memory.words.save", { page: d.page, mark: data.wordsMark, words: listed(d.text) });
    busy.value = false;
    if (!done) return;
    setDraft(name, null);
    notice.value = { text: "已保存。" };
    refocus();
  };
  const leave = () => {
    setDraft(name, null);
    refocus();
  };
  return (
    <div class="m-editor" ref={box} onKeyDown={onSave(() => void save())}>
      {now !== d.was && <div class="m-hint warn"><span>你编辑的时候，这里在别处被改成了：{now ? now.replaceAll("\n", "、") : "（空）"}。保存会用你写的换掉它。</span></div>}
      <label>
        <span>一行一个，只写正确写法</span>
        <textarea class="field" value={d.text} placeholder={"王珞珈\n项目周会群"} onInput={(e) => setDraft(name, { ...d, touched: true, text: e.currentTarget.value })} />
        <small>最常说的写在前面。不到 1 秒的短句用不上。</small>
      </label>
      {sure.value
        ? <Sure text="放弃没保存的修改？" yes="放弃" no="继续编辑" onYes={leave} onNo={() => (sure.value = false)} />
        : (
          <div class="m-actions">
            <Button look="primary" onClick={() => void save()}>保存</Button>
            <Button onClick={() => (same ? leave() : (sure.value = true))}>取消</Button>
          </div>
        )}
    </div>
  );
}
