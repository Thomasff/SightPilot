import { signal, useSignal } from "@preact/signals";
import { AppWindow, CheckCheck, Inbox, MessageCircle, Route, RotateCcw, SlidersHorizontal, X } from "lucide-preact";
import type { ComponentChildren } from "preact";
import { useEffect } from "preact/hooks";
import { type Choice, More } from "../history/Menu";
import { connected, onEvent, proposals, request } from "../link";
import type { Page } from "../protocol";
import { type Key, t } from "../text";
import { Button } from "../ui";
import { ChangeBar } from "./changes";
import { Chat } from "./chat";
import { change, changes, chatOn, chatOpen, data, draftsOn, failure, notice, overview, page, type PageId, reload, reviews, select } from "./data";
import { Entries, freshOn, Prefs, restore } from "./entries";
import "./memory.css";
import { refocus } from "./parts";
import { Proposals } from "./proposals";
import { Review, ReviewBar } from "./review";
import { Rules } from "./rules";
import { Words } from "./words";

const MANY_APPS = 10;   // from here on, a box to search them

/** The manager window's page of memories and rules. Each new `page` is a wish to go there, the same place again too. */
export function MemoryPage({ page: wanted }: { page: Page }) {
  useEffect(() => {
    if (wanted.tab === "proposals") select("proposals");
    else if (wanted.app) select("app:" + wanted.app);
    else void reload();
  }, [wanted]);
  useEffect(() => {
    const stop = onEvent((e) => {
      if (e.type === "memory.changed") void reload();
    });
    const again = () => void reload();
    window.addEventListener("focus", again);
    return () => {
      stop();
      window.removeEventListener("focus", again);
    };
  }, []);
  // After the core was away, whatever is shown may be old.
  useEffect(() => {
    if (connected.value) void reload();
  }, [connected.value]);

  if (!overview.value || !page.value)
    return failure.value ? <div class="memory"><Failure /></div> : null;
  return (
    <div class={chatOpen.value ? "memory talking" : "memory"}>
      <Side />
      <Main at={page.value} />
      {chatOpen.value && <Chat at={page.value} />}
    </div>
  );
}

function Failure() {
  return (
    <div class="m-failure" role="alert">
      <p>{failure.value}</p>
      <Button onClick={() => void reload()}>{t("common.again")}</Button>
    </div>
  );
}

/** By app; null for one without. */
const icons = signal<Record<string, string | null>>({});

function AppIcon({ id }: { id: string }) {
  useEffect(() => {
    if (icons.value[id]) return;
    const keep = (icon: string | null) => (icons.value = { ...icons.value, [id]: icon });
    request("host.app-icon", { app: id }).then(keep, () => keep(null));
  }, [id]);
  const icon = icons.value[id];
  // Until it is known, only its place: a stand-in would be seen changing.
  if (icon === undefined) return <span class="m-icon" />;
  return icon ? <img class="m-icon" src={icon} alt="" /> : <AppWindow size={16} />;
}

function Side() {
  const search = useSignal("");
  const at = page.value!;
  const known = overview.value!.apps;
  // Opened for an app nothing is known about yet.
  const apps = at.startsWith("app:") && !known.some((a) => a.id === at.slice(4)) && data.value?.page === at
    ? [...known, { id: at.slice(4), name: data.value.name, fresh: 0 }] : known;
  const found = apps.filter((a) => (a.name + a.id).toLowerCase().includes(search.value.trim().toLowerCase()));
  const item = (id: PageId, name: string, icon: ComponentChildren, mark?: ComponentChildren) => (
    <button key={id} type="button" class="m-item" aria-current={at === id ? "page" : undefined} onClick={() => select(id)}>
      {icon}
      <span class="m-name" data-hint={name}>{name}</span>
      {draftsOn(id).some(([, x]) => x.touched) && <span class="m-draft">{t("memory.side.draft")}</span>}
      {chatOn(id).busy ? <span class="m-draft">{t("memory.side.thinking")}</span> : changes.value.some((c) => c.page === id) && <span class="m-draft">{t("memory.side.unsaved")}</span>}
      {mark}
    </button>
  );
  return (
    <nav class="m-side" aria-label={t("tabs.memory")}>
      {item("proposals", t("memory.pages.proposals"), <Inbox size={16} />, proposals.value > 0 && <span class="m-count" aria-label={t("memory.side.items", { count: proposals.value })}>{proposals.value}</span>)}
      {item("prefs", t("memory.pages.prefs"), <SlidersHorizontal size={16} />)}
      {item("flows", t("memory.pages.flows"), <Route size={16} />)}
      <h2>{t("memory.side.apps")}</h2>
      {apps.length > MANY_APPS && (
        <input class="field" type="search" aria-label={t("memory.side.find")} placeholder={t("memory.side.find")} value={search.value} onInput={(e) => (search.value = e.currentTarget.value)} />
      )}
      {found.map((a) => item(`app:${a.id}`, a.name, <AppIcon id={a.id} />, a.fresh > 0 && <span class="m-fresh" data-hint={t("memory.side.freshHint", { count: a.fresh })}>{t("memory.side.fresh", { count: a.fresh })}</span>))}
      {apps.length === 0 && <p class="m-none">{t("memory.side.none")}</p>}
      {apps.length > 0 && found.length === 0 && <p class="m-none">{t("memory.side.notFound")}</p>}
    </nav>
  );
}

const NAMES: Record<PageId, Key> = { proposals: "memory.pages.proposals", prefs: "memory.pages.prefs", flows: "memory.pages.flows" };

function Main({ at }: { at: PageId }) {
  const d = data.value?.page === at ? data.value : null;
  const offered = reviews.value[at];
  const more: Choice[] = [
    ...(d && freshOn() > 0 ? [{ name: t("memory.seenAll"), icon: <CheckCheck size={15} />, key: "a", go: () => void change("memory.seen", { page: at }) }] : []),
    ...(d?.restorable ? [{ name: t("memory.review.title"), icon: <RotateCcw size={15} />, key: "r", go: () => void restore(at) }] : []),
  ];
  return (
    <div class="m-main">
      <div class="m-scroll" key={`${at}${offered ? ":review" : ""}`}>
        <div class="m-page">
          <header class="m-top">
            <h1 tabIndex={-1}>{NAMES[at] ? t(NAMES[at]) : d?.name}</h1>
            {!offered && more.length > 0 && <More label={t("memory.more")} choices={more} />}
            {!chatOpen.value && <Button icon={<MessageCircle size={14} />} onClick={() => (chatOpen.value = true)}>{t("memory.chat.title")}</Button>}
          </header>
          {failure.value ? <Failure /> : offered ? <Review offer={offered} /> : at === "proposals" ? <Proposals /> : d && (
            <>
              {d.bad.map((b) => <div key={b.path} class="m-hint bad"><b>{b.path.split("/").at(-1)}</b>{t("common.sentence", { text: b.why })}</div>)}
              {at === "prefs" ? <><Prefs data={d} /><Rules data={d} /><Words data={d} /></>
                : at === "flows" ? (
                  <Entries data={d} group="preference" title={t("memory.flows.title")} add={t("memory.flows.add")}
                    empty={t("memory.flows.empty")} />
                ) : (
                  <>
                    <Rules data={d} />
                    <Entries data={d} group="experience" title={t("memory.tips.title")} add={t("memory.tips.add")}
                      empty={t("memory.tips.empty", { app: d.name })} />
                    <Entries data={d} group="preference" title={t("memory.names.title")} add={t("memory.names.add")}
                      empty={t("memory.names.empty", { app: d.name })} />
                    <Words data={d} />
                  </>
                )}
            </>
          )}
        </div>
      </div>
      <div class="m-foot">
        {notice.value && (
          <div class={`m-notice${notice.value.bad ? " bad" : ""}`} role={notice.value.bad ? "alert" : "status"}>
            <span class="m-grow">{notice.value.text}</span>
            {notice.value.to && <Button look="quiet" onClick={() => (select(notice.value!.to!), refocus())}>{t("common.look")}</Button>}
            <Button look="quiet" icon={<X size={14} />} label={t("common.close")} onClick={() => (notice.value = null)} />
          </div>
        )}
        {offered ? <ReviewBar page={at} offer={offered} /> : <ChangeBar at={at} />}
      </div>
    </div>
  );
}
