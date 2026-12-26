import { ExternalLink, Pencil, Plus, Trash2 } from "lucide-preact";
import type { Ref } from "preact";
import { useEffect, useId, useRef, useState } from "preact/hooks";
import { More } from "../history/Menu";
import { request, settings } from "../link";
import type { MainModel, QuickModel } from "../protocol";
import { t } from "../text";
import { Button, Segments } from "../ui";
import { Aside, Group, Row } from "./parts";
import { change, notice } from "./save";
import { company, deepSeek, isOf, mainInUse, qwen, remarks, type Service, type Tested, verdict } from "./services";

type Saved = MainModel | QuickModel;

/** Its text is read only when it is sent, and kept nowhere else. */
export function KeyInput({ box, onEnter, label = t("key.input"), hint = t("key.inputHint") }: {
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
      notice.value = { text: t("key.test.of", { name, text }), bad };
    } catch (e) {
      notice.value = { text: t("key.test.failed", { name, why: (e as Error).message }), bad: true };
    }
    setBusy(false);
  }
  return <Button disabled={busy} onClick={() => void test()}>{busy ? t("key.testing") : t("key.testIt")}</Button>;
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
  return <Button look="quiet" icon={<ExternalLink size={14} />} onClick={() => void open()}>{t("key.get", { who: company(of.url) })}</Button>;
}

/** Throws with a message for the user. What was typed stays either way: the key may yet turn out to be for another address.
 *  @param id the one it takes the place of */
export async function sendKey(box: HTMLInputElement, id: string | null, at: { name: string; url: string }) {
  if (!box.value.trim()) throw new Error(t("key.missing"));
  await request("settings.key", { key: box.value, ...at, ...(id && { id }) });
}

export function KeySection() {
  const { hasKey, keys, key, quicks, quick } = settings.value!.model;
  const main = mainInUse(settings.value!.model);
  return (
    <>
      <p class="lead">{t("key.lead")}</p>
      <List title={t("key.main")} all={keys} use={key} quick={false} />
      {keys.length > 0 && !hasKey && <p class="warn">{t("key.broken")}</p>}
      {keys.length > 1 && <p class="aside">{t("key.switch")}</p>}
      {main && !isOf(deepSeek, main) && <p class="aside">{t("key.untested", { name: main.label })}</p>}
      <List title={t("key.quick")} all={quicks} use={quick?.id ?? null} quick />
      <Aside more={<p>{t("key.quickMore")}</p>}>{t("key.quickAbout")}</Aside>
      <Aside more={
        <>
          <p>{t("key.safeMore1")}</p>
          <p>{t("key.safeMore2")}</p>
        </>
      }>{t("key.safe")}</Aside>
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
      text: next && !quick ? t("key.deletedNow", { name: x.label, next: next.label }) : t(quick && x.id === use ? "key.deletedQuick" : "key.deleted", { name: x.label }),
    });
    setDeleting(null);
  }
  const loss = (x: Saved) => x.id !== use ? "" : quick ? t("key.delete.quick")
    : all.length > 1 ? t("key.delete.next", { next: all.find((k) => k.id !== x.id)!.label }) : t("key.delete.last");

  return (
    <>
      <Group title={title}>
        {all.map((x) => editing === x.id ? <Editor key={x.id} quick={quick} was={x} onDone={() => edit(null)} />
          : deleting === x.id ? (
            <Row key={x.id} title={t("key.delete.title", { name: x.label })} about={[loss(x), t("key.delete.about")].filter(Boolean).join(t("common.gap"))}>
              <Button look="danger" onClick={() => void forget(x)}>{t("common.delete")}</Button>
              <Button onClick={() => setDeleting(null)}>{t("common.cancel")}</Button>
            </Row>
          ) : (
            <div class="row" key={x.id}>
              <Choice group={group} on={x.id === use} title={x.label} about={about(x)} onPick={() => void pick(x.id, t("key.switched", { name: x.label }))} />
              {x.id === use && <TestButton quick={quick} name={x.label} />}
              <More label={t("common.moreOf", { name: x.label })} choices={[
                { name: t("key.change"), icon: <Pencil size={15} />, key: "e", go: () => edit(x.id) },
                { name: t("common.delete"), icon: <Trash2 size={15} />, key: "Backspace", danger: true, go: () => (edit(null), setDeleting(x.id)) },
              ]} />
            </div>
          ))}
        {quick && (all.length > 0 ? (
          <div class="row">
            <Choice group={group} on={use === null} title={t("key.none")} about={t("key.noneAbout")} onPick={() => void pick(null, t("key.nowMain"))} />
          </div>
        ) : !adding && <Row title={t("key.unset")} about={t("key.unsetAbout")} />)}
        {adding && <Editor key="new" quick={quick} like={all.find((x) => x.id === use)} onDone={all.length > 0 || quick ? () => edit(null) : undefined} />}
      </Group>
      {!adding && <Button icon={<Plus size={16} />} onClick={() => edit("new")}>{quick ? t("key.addQuick") : t("key.addMain")}</Button>}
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
  if ("context" in x && !x.hasKey) return t("key.unreadable");
  return [x.name, x.url ? company(x.url) : t("key.sameUrl"), !x.hasKey && t(x.url ? "key.noKey" : "key.sameKey")].filter(Boolean).join(t("common.clause"));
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
    if (!called) return setProblem(t("key.no.name"));
    if (!quick && !at) return setProblem(t("key.no.url"));
    if (room && !/^\d+$/.test(room)) return setProblem(t("key.no.context"));
    if (!quick && !key.current!.value.trim() && !same) return setProblem(was ? t("key.no.newKey") : t("key.missing"));
    if (quick && at && !key.current!.value.trim() && !(same && was.hasKey)) return setProblem(t("key.missing"));
    try {
      await request(quick ? "settings.quick" : "settings.key", {
        id: was?.id, label: label.current!.value.trim(), key: key.current!.value, name: called, url: at,
        ...(!quick && { context: room ? Number(room) : null }),
      });
      notice.value = { text: was ? t("common.saved") : t("key.savedNew") };
      key.current && (key.current.value = "");
      onDone?.();
    } catch (e) {
      setProblem((e as Error).message);
    }
  }
  const onEnter = (e: KeyboardEvent) => e.key === "Enter" && !e.isComposing && void store();

  const hint = was?.hasKey && same ? t("key.hint.saved") : quick && !at ? t("key.hint.main") : !ours ? t("key.hint.other") : quick ? undefined : t("key.hint.deepSeek");
  const labelOf = (part: "service" | "name" | "url" | "context" | "key" | "label") => t(quick ? "key.ofQuick" : "key.ofMain", { what: t(`key.parts.${part}`) });
  const custom = from && !isOf(best, from) ? from : undefined;
  return (
    <>
      <Row title={t("key.service")} about={ours ? (quick ? t("key.about.quick") : t("key.about.main")) : quick ? t("key.about.otherQuick") : t("key.about.other")}>
        <Segments label={labelOf("service")} value={ours ? "ours" : "other"} onChange={(v) => (setOurs(v === "ours"), setProblem(""))}
          options={[{ value: "ours", text: t("key.best", { name: best.title }) }, { value: "other", text: t("key.other") }]} />
      </Row>
      {ours ? <Row title={t("key.model")}><span class="path">{best.name}</span></Row> : (
        <>
          <Row title={t("key.model")}>
            <input ref={name} class="field" aria-label={labelOf("name")} defaultValue={custom?.name} spellcheck={false} onKeyDown={onEnter} />
          </Row>
          <Row title={t("key.url")} about={remarks(at, quick)}>
            <input class="field" aria-label={labelOf("url")} placeholder={quick ? t("key.urlMain") : "https://…/v1"} value={url} spellcheck={false}
              onInput={(e) => setUrl(e.currentTarget.value)} onKeyDown={onEnter} />
          </Row>
          {!quick && (
            <Row title={t("key.context")} about={t("key.contextAbout")}>
              <input ref={context} class="field" inputMode="numeric" aria-label={labelOf("context")} placeholder={t("key.contextHint")}
                defaultValue={(custom as Partial<MainModel> | undefined)?.context ?? undefined} onKeyDown={onEnter} />
            </Row>
          )}
        </>
      )}
      <Row title={t("key.key")} about={ours && <GetKey of={best} />}>
        <KeyInput box={key} onEnter={() => void store()} label={labelOf("key")} hint={hint} />
      </Row>
      <Row title={t("key.label")} about={t("key.labelAbout")}>
        <input ref={label} class="field" aria-label={labelOf("label")} defaultValue={was?.label} maxLength={40} spellcheck={false}
          placeholder={was ? was.label : quick ? t("key.labelQuick") : t("key.labelMain")} onKeyDown={onEnter} />
      </Row>
      <div class="row end">
        <p role="alert" class="bad what">{problem}</p>
        {onDone && <Button onClick={onDone}>{t("common.cancel")}</Button>}
        <Button look="primary" onClick={() => void store()}>{t("common.save")}</Button>
      </div>
    </>
  );
}
