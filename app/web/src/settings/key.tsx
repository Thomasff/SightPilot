import { Plus } from "lucide-preact";
import type { Ref } from "preact";
import { useEffect, useId, useRef, useState } from "preact/hooks";
import { request, settings } from "../link";
import type { QuickModel, SavedKey } from "../protocol";
import { Button } from "../ui";
import { Group, Row } from "./parts";
import { change, notice } from "./save";

/** Its text is read once, when it is sent, and kept nowhere else. */
export function KeyInput({ box, onEnter, label = "模型密钥", hint = "按 Ctrl+V 粘贴密钥，通常以 sk- 开头" }: {
  box: Ref<HTMLInputElement>; onEnter: () => void; label?: string; hint?: string;
}) {
  return (
    <input ref={box} class="field" type="password" aria-label={label} placeholder={hint}
      autocomplete="new-password" autocapitalize="off" spellcheck={false}
      onKeyDown={(e) => e.key === "Enter" && !e.isComposing && onEnter()} />
  );
}

/** Asks the model in use something short. */
function TestButton({ quick, name }: { quick: boolean; name: string }) {
  const [busy, setBusy] = useState(false);
  async function test() {
    setBusy(true);
    notice.value = null;
    try {
      const { ms } = await request<{ ms: number }>("settings.test", { quick });
      notice.value = { text: `“${name}”连接正常，${(ms / 1000).toFixed(1)} 秒答完。` };
    } catch (e) {
      notice.value = { text: `“${name}”没有连上。${(e as Error).message}`, bad: true };
    }
    setBusy(false);
  }
  return <Button disabled={busy} onClick={() => void test()}>{busy ? "正在测试…" : "测试连接"}</Button>;
}

/** Throws with a message for the user; what was typed then stays for correcting.
 *  @param id the one it takes the place of */
export async function sendKey(box: HTMLInputElement, id?: string | null) {
  if (!box.value.trim()) throw new Error("还没有填密钥");
  await request("settings.key", { key: box.value, ...(id && { id }) });
  box.value = "";
}

export function KeySection() {
  const { hasKey, keys, key, quicks, quick } = settings.value!.model;
  return (
    <>
      <p class="lead">助手靠云端模型看屏幕和想步骤，要用你自己的 DeepSeek API 密钥，费用由 DeepSeek 向你收取。没有密钥不能开始任务。</p>
      <Saved title="主模型" all={keys} use={key} quick={false} />
      {keys.length > 0 && !hasKey && <p class="warn">正在用的这把密钥解不开，可能是从别的电脑或账户拷来的。点“更改”重新填一次。</p>}
      <p class="aside">点名字就能换着用。正在做的任务会用原来那把做完，下一个任务起用新的。</p>
      <Saved title="快速模型（可选）" all={quicks} use={quick?.id ?? null} quick />
      <p class="aside">选一个更便宜、更快的模型，专门做起标题这类小事，操作电脑仍用主模型。换成别家的接口时，对话里的文字会发到那里，不发截图。</p>
      <h3>存在哪里</h3>
      <p class="aside">
        只存在这台电脑上，在 SightPilot 数据文件夹里以 .key 结尾的文件里，每把一个，由 Windows 按你的账户加密。别的 Windows 账户或别的电脑拿到这些文件也解不开，但用你的账户运行的程序仍有办法解开，所以别运行来路不明的软件。
      </p>
      <p class="aside">密钥只在向模型发请求时使用，保存后不再显示，也不会写进历史、设置文件或日志。你起的名字会写进设置文件。</p>
    </>
  );
}

/** What is saved for the main or the quick model, one of them in use. */
function Saved({ title, all, use, quick }: { title: string; all: (SavedKey | QuickModel)[]; use: string | null; quick: boolean }) {
  // An id, or "new".
  const [editing, setEditing] = useState<string | null>(null);
  const [deleting, setDeleting] = useState<string | null>(null);
  const group = useId();
  const adding = editing === "new" || !quick && all.length === 0;
  const edit = (id: string | null) => {
    if (id) notice.value = null;
    setEditing(id);
    setDeleting(null);
  };
  const pick = (id: string | null, text: string) => change(() => request("settings.use", { quick, id }), { text });

  async function forget(x: SavedKey) {
    const next = x.id === use && all.find((k) => k.id !== x.id);
    await change(() => request("settings.forget", { quick, id: x.id }), {
      text: `“${x.label}”已删除。` + (x.id !== use ? "" : quick ? "小事改由主模型做。" : next ? `现在用“${next.label}”。` : ""),
    });
    setDeleting(null);
  }
  const loss = (x: SavedKey) => x.id !== use ? "" : quick ? "删除后小事由主模型做。"
    : all.length > 1 ? `删除后改用“${all.find((k) => k.id !== x.id)!.label}”。` : "删除后不能开始新任务，要用时得重新填。";

  return (
    <>
      <Group title={title}>
        {all.map((x) => editing === x.id ? <Editor key={x.id} quick={quick} was={x} onDone={() => edit(null)} />
          : deleting === x.id ? (
            <Row key={x.id} title={`删除“${x.label}”？`} about={`${loss(x)}服务商网站上的密钥不受影响。`}>
              <Button look="danger" onClick={() => void forget(x)}>删除</Button>
              <Button onClick={() => setDeleting(null)}>取消</Button>
            </Row>
          ) : (
            <div class="row" key={x.id}>
              <Choice group={group} on={x.id === use} title={x.label} about={about(x)} onPick={() => void pick(x.id, `已换成“${x.label}”。`)} />
              {x.id === use && <TestButton quick={quick} name={x.label} />}
              <Button aria-label={`更改“${x.label}”`} onClick={() => edit(x.id)}>更改</Button>
              <Button look="danger" aria-label={`删除“${x.label}”`} onClick={() => (edit(null), setDeleting(x.id))}>删除</Button>
            </div>
          ))}
        {quick && (all.length > 0 ? (
          <div class="row">
            <Choice group={group} on={use === null} title="不用" about="小事也由主模型做" onPick={() => void pick(null, "小事改由主模型做。")} />
          </div>
        ) : !adding && <Row title="没有设置" about="起标题这类小事也由主模型做。" />)}
        {adding && <Editor key="new" quick={quick} like={all.find((x) => x.id === use)} onDone={all.length > 0 || quick ? () => edit(null) : undefined} />}
      </Group>
      {!adding && <Button icon={<Plus size={16} />} onClick={() => edit("new")}>{quick ? "添加快速模型" : "添加密钥"}</Button>}
    </>
  );
}

function Choice(p: { group: string; on: boolean; title: string; about?: string; onPick: () => void }) {
  return (
    <label class="what choice">
      <input type="radio" name={p.group} checked={p.on} onChange={p.onPick} />
      <span class="path">{p.title}{p.about && <small>{p.about}</small>}</span>
    </label>
  );
}

function about(x: SavedKey | QuickModel) {
  if (!("url" in x)) return x.hasKey ? undefined : "这把密钥解不开，要重新填";
  return `${x.name}，${x.url || "和主模型用同一个接口"}${x.hasKey ? "" : x.url ? "，没有密钥" : "，用主模型的密钥"}`;
}

/** `was` is what it changes; a new one may start out `like` another. */
function Editor({ quick, was, like, onDone }: { quick: boolean; was?: SavedKey | QuickModel; like?: SavedKey | QuickModel; onDone?: () => void }) {
  const from = (was ?? like) as Partial<QuickModel> | undefined;
  const [url, setUrl] = useState(from?.url ?? "");
  const [problem, setProblem] = useState("");
  const label = useRef<HTMLInputElement>(null);
  const name = useRef<HTMLInputElement>(null);
  const key = useRef<HTMLInputElement>(null);
  // Only when a click opened it.
  useEffect(() => void (onDone && label.current!.focus()), []);

  async function store() {
    const called = label.current!.value.trim();
    if (quick && !name.current!.value.trim()) return setProblem("还没有填模型名称");
    if (!was && !quick && !key.current!.value.trim()) return setProblem("还没有填密钥");
    try {
      await request(quick ? "settings.quick" : "settings.key",
        { id: was?.id, label: called, key: key.current!.value, ...(quick && { name: name.current!.value, url }) });
      notice.value = { text: was ? "已保存。" : "已保存，现在就用它。点“测试连接”可以看能不能用。" };
      key.current && (key.current.value = "");
      onDone?.();
    } catch (e) {
      setProblem((e as Error).message);
    }
  }
  const onEnter = (e: KeyboardEvent) => e.key === "Enter" && !e.isComposing && void store();

  const kept = was?.hasKey && (!quick || url.trim().replace(/\/+$/, "") === from!.url);
  const hint = kept ? "已保存，不改就留空" : !quick ? undefined : url.trim() ? "这个接口的密钥，不需要就留空" : "留空就用主模型的密钥";
  const what = quick ? "快速模型的" : "";
  return (
    <>
      <Row title="名字" about="自己起，方便认">
        <input ref={label} class="field" aria-label={`${what}名字`} defaultValue={was?.label} maxLength={40} spellcheck={false}
          placeholder={was ? was.label : quick ? "留空就用模型名称" : "比如“自己的”“公司的”，可以留空"} onKeyDown={onEnter} />
      </Row>
      {quick && (
        <>
          <Row title="模型名称">
            <input ref={name} class="field" aria-label="快速模型的名称" defaultValue={from?.name} spellcheck={false} onKeyDown={onEnter} />
          </Row>
          <Row title="接口地址" about="要兼容 OpenAI 格式">
            <input class="field" aria-label="快速模型的接口地址" placeholder="留空就用主模型的接口" value={url} spellcheck={false}
              onInput={(e) => setUrl(e.currentTarget.value)} onKeyDown={onEnter} />
          </Row>
        </>
      )}
      <Row title="密钥">
        <KeyInput box={key} onEnter={() => void store()} label={`${what || "模型"}密钥`} hint={hint} />
      </Row>
      <div class="row end">
        <p role="alert" class="bad what">{problem}</p>
        {onDone && <Button onClick={onDone}>取消</Button>}
        <Button look="primary" onClick={() => void store()}>保存</Button>
      </div>
    </>
  );
}
