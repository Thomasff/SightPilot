import { ExternalLink, Pencil, Plus, Trash2 } from "lucide-preact";
import type { Ref } from "preact";
import { useEffect, useId, useRef, useState } from "preact/hooks";
import { More } from "../history/Menu";
import { request, settings } from "../link";
import type { MainModel, QuickModel } from "../protocol";
import { Button, Segments } from "../ui";
import { Aside, Group, Row } from "./parts";
import { change, notice } from "./save";
import { company, deepSeek, isOf, mainInUse, qwen, type Service, spaced, type Tested, verdict } from "./services";

type Saved = MainModel | QuickModel;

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
      const { text, bad } = verdict(await request<Tested>("settings.test", { quick }));
      notice.value = { text: `“${name}”${text}`, bad };
    } catch (e) {
      notice.value = { text: `“${name}”没有连上。${(e as Error).message}`, bad: true };
    }
    setBusy(false);
  }
  return <Button disabled={busy} onClick={() => void test()}>{busy ? "正在测试…" : "测试连接"}</Button>;
}

/** Opens the page of a service where a key can be made.
 *  @param say shows what went wrong, null when nothing did */
export function GetKey({ of, say = (text) => (notice.value = text ? { text, bad: true } : null) }: { of: Service; say?: (text: string | null) => void }) {
  async function open() {
    try {
      await request("host.open", { url: of.keys });
      say(null);
    } catch (e) {
      say((e as Error).message);
    }
  }
  return <Button look="quiet" icon={<ExternalLink size={14} />} onClick={() => void open()}>{`去${spaced(company(of.url))}获取密钥`}</Button>;
}

/** Throws with a message for the user; what was typed then stays for correcting.
 *  @param id the one it takes the place of */
export async function sendKey(box: HTMLInputElement, id: string | null, at: { name: string; url: string }) {
  if (!box.value.trim()) throw new Error("还没有填密钥");
  await request("settings.key", { key: box.value, ...at, ...(id && { id }) });
  box.value = "";
}

export function KeySection() {
  const { hasKey, keys, key, quicks, quick } = settings.value!.model;
  const main = mainInUse(settings.value!.model);
  return (
    <>
      <p class="lead">助手靠大模型看屏幕和想步骤，用的是你自己的 API 密钥，费用由服务商向你收取。</p>
      <List title="主模型" all={keys} use={key} quick={false} />
      {keys.length > 0 && !hasKey && <p class="warn">正在用的这把密钥解不开，可能是从别的电脑或账户拷来的。点右边的“···”，选“更改”重新填一次。</p>}
      {keys.length > 1 && <p class="aside">点名字就能换着用，从下一个任务起生效。</p>}
      {main && !isOf(deepSeek, main) && <p class="aside">“{main.label}”没有用助手的任务测过，建议先点“测试连接”，看它能不能看图、点得准不准。</p>}
      <List title="快速模型（可选）" all={quicks} use={quick?.id ?? null} quick />
      <Aside more={<p>操作电脑仍用主模型。快速模型用别家的服务时，相关文字会发到那里，不发截图。</p>}>快速模型更便宜、更快，专门做起标题这类小事。</Aside>
      <Aside more={
        <>
          <p>密钥在 SightPilot 数据文件夹里以 .key 结尾的文件里，每把一个，由 Windows 按你的账户加密。别的 Windows 账户或别的电脑拿到这些文件也解不开，但用你的账户运行的程序仍有办法解开，所以别运行来路不明的软件。</p>
          <p>密钥只在向模型发请求时使用，保存后不再显示，也不会写进历史、设置文件或日志。你起的名字会写进设置文件。</p>
        </>
      }>密钥加密后只存在这台电脑上。</Aside>
    </>
  );
}

/** What is saved for the main or the quick model, one of them in use. */
function List({ title, all, use, quick }: { title: string; all: Saved[]; use: string | null; quick: boolean }) {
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

  async function forget(x: Saved) {
    const next = x.id === use && all.find((k) => k.id !== x.id);
    await change(() => request("settings.forget", { quick, id: x.id }), {
      text: `“${x.label}”已删除。` + (x.id !== use ? "" : quick ? "小事改由主模型做。" : next ? `现在用“${next.label}”。` : ""),
    });
    setDeleting(null);
  }
  const loss = (x: Saved) => x.id !== use ? "" : quick ? "删除后小事由主模型做。"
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
              <More label={`“${x.label}”的更多操作`} choices={[
                { name: "更改", icon: <Pencil size={15} />, key: "e", go: () => edit(x.id) },
                { name: "删除", icon: <Trash2 size={15} />, key: "Backspace", danger: true, go: () => (edit(null), setDeleting(x.id)) },
              ]} />
            </div>
          ))}
        {quick && (all.length > 0 ? (
          <div class="row">
            <Choice group={group} on={use === null} title="不用" about="小事也由主模型做" onPick={() => void pick(null, "小事改由主模型做。")} />
          </div>
        ) : !adding && <Row title="没有设置" about="起标题这类小事也由主模型做。" />)}
        {adding && <Editor key="new" quick={quick} like={all.find((x) => x.id === use)} onDone={all.length > 0 || quick ? () => edit(null) : undefined} />}
      </Group>
      {!adding && <Button icon={<Plus size={16} />} onClick={() => edit("new")}>{quick ? "添加快速模型" : "添加主模型"}</Button>}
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

function about(x: Saved) {
  const where = x.url ? `${x.name}，${company(x.url)}` : `${x.name}，和主模型用同一个接口`;
  if ("context" in x) return x.hasKey ? where : "这把密钥解不开，要重新填";
  return where + (x.hasKey ? "" : x.url ? "，没有密钥" : "，用主模型的密钥");
}

/** `was` is what it changes; a new one may start out `like` another. */
function Editor({ quick, was, like, onDone }: { quick: boolean; was?: Saved; like?: Saved; onDone?: () => void }) {
  const from = was ?? like;
  const best = quick ? qwen : deepSeek;
  const [ours, setOurs] = useState(!from || isOf(best, from));
  const [url, setUrl] = useState(from && !isOf(best, from) ? from.url : "");
  const [problem, setProblem] = useState("");
  const label = useRef<HTMLInputElement>(null);
  const name = useRef<HTMLInputElement>(null);
  const context = useRef<HTMLInputElement>(null);
  const key = useRef<HTMLInputElement>(null);
  // Only when a click opened it.
  useEffect(() => void (onDone && key.current!.focus()), []);

  const at = (ours ? best.url : url).trim().replace(/\/+$/, "");
  const same = !!was && at === was.url;

  async function store() {
    const called = ours ? best.name : name.current!.value.trim();
    const room = ours ? "" : context.current?.value.trim() ?? "";
    if (!called) return setProblem("还没有填模型名称");
    if (!quick && !at) return setProblem("还没有填接口地址");
    if (room && !/^\d+$/.test(room)) return setProblem("上下文长度要填整数，不清楚就留空");
    if (!quick && !key.current!.value.trim() && !same) return setProblem(was ? "换了接口地址，密钥要重新填" : "还没有填密钥");
    if (quick && at && !key.current!.value.trim() && !(same && was.hasKey)) return setProblem("还没有填密钥");
    try {
      await request(quick ? "settings.quick" : "settings.key", {
        id: was?.id, label: label.current!.value.trim(), key: key.current!.value, name: called, url: at,
        ...(!quick && { context: room ? Number(room) : null }),
      });
      notice.value = { text: was ? "已保存。" : "已保存，现在就用它。点“测试连接”可以看能不能用。" };
      key.current && (key.current.value = "");
      onDone?.();
    } catch (e) {
      setProblem((e as Error).message);
    }
  }
  const onEnter = (e: KeyboardEvent) => e.key === "Enter" && !e.isComposing && void store();

  const hint = was?.hasKey && same ? "已保存，不改就留空" : quick && !at ? "留空就用主模型的密钥" : ours ? undefined : "这个接口的密钥，本机模型不需要的可以随便填";
  const what = quick ? "快速模型的" : "主模型的";
  const custom = from && !isOf(best, from) ? from : undefined;
  return (
    <>
      <Row title="服务" about={ours ? (quick ? "便宜，判断是不是在叫助手、审查命令都测过。相关文字会发给阿里云，不发截图" : "看图和操作电脑都用它测过") : quick ? "要兼容 OpenAI 格式" : "要兼容 OpenAI 格式，还要能看图。没有测过的可能点不准"}>
        <Segments label={`${what}服务`} value={ours ? "ours" : "other"} onChange={(v) => (setOurs(v === "ours"), setProblem(""))}
          options={[{ value: "ours", text: `${best.title}（推荐）` }, { value: "other", text: "其他" }]} />
      </Row>
      {ours ? <Row title="模型名称"><span class="path">{best.name}</span></Row> : (
        <>
          <Row title="模型名称">
            <input ref={name} class="field" aria-label={`${what}名称`} defaultValue={custom?.name} spellcheck={false} onKeyDown={onEnter} />
          </Row>
          <Row title="接口地址">
            <input class="field" aria-label={`${what}接口地址`} placeholder={quick ? "留空就用主模型的接口" : "https://…/v1"} value={url} spellcheck={false}
              onInput={(e) => setUrl(e.currentTarget.value)} onKeyDown={onEnter} />
          </Row>
          {!quick && (
            <Row title="上下文长度（可选）" about="模型一次最多能收多少 token，至少 64000。填了会提前压缩对话，免得超出">
              <input ref={context} class="field" inputMode="numeric" aria-label="主模型的上下文长度" placeholder="不清楚就留空"
                defaultValue={(custom as Partial<MainModel> | undefined)?.context ?? undefined} onKeyDown={onEnter} />
            </Row>
          )}
        </>
      )}
      <Row title="密钥" about={ours && <GetKey of={best} />}>
        <KeyInput box={key} onEnter={() => void store()} label={`${what}密钥`} hint={hint} />
      </Row>
      <Row title="名字" about="自己起，方便认">
        <input ref={label} class="field" aria-label={`${what}名字`} defaultValue={was?.label} maxLength={40} spellcheck={false}
          placeholder={was ? was.label : quick ? "留空就用模型名称" : "比如“自己的”“公司的”，可以留空"} onKeyDown={onEnter} />
      </Row>
      <div class="row end">
        <p role="alert" class="bad what">{problem}</p>
        {onDone && <Button onClick={onDone}>取消</Button>}
        <Button look="primary" onClick={() => void store()}>保存</Button>
      </div>
    </>
  );
}
