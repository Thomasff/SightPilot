import { signal } from "@preact/signals";
import { render } from "preact";
import { HistoryPage } from "../history";
import { onEvent, proposals, settings, updates } from "../link";
import { MemoryPage } from "../memory";
import type { Page } from "../protocol";
import { SettingsPage } from "../settings";
import { SkillsPage } from "../skills";
import { t } from "../text";
import "../ui";
import { First } from "../welcome";
import "./manager.css";

const TABS = ["history", "memory", "skills", "settings"] as const;

const hash = location.hash.slice(1);
const page = signal<Page>({ tab: TABS.find((t) => t === hash) ?? "history" });
onEvent((e) => {
  if (e.type === "host.page") page.value = e.page;
});

function Manager() {
  if (!settings.value) return null;
  if (!settings.value.welcomed || settings.value.tour !== "off") return <First />;
  const tab = { proposals: "memory", key: "settings" }[page.value.tab as string] ?? page.value.tab;
  return (
    <div class="manager">
      <nav class="tabs glass" role="tablist">
        {TABS.map((id) => (
          <button key={id} type="button" role="tab" aria-selected={id === tab} onClick={() => (page.value = { tab: id })}>
            {t(`tabs.${id}`)}
            {id === "memory" && proposals.value > 0 && <span class="count" data-hint={t("tabs.toReview", { count: proposals.value })}>{proposals.value}</span>}
            {id === "settings" && updates.value?.latest && <span class="new" role="img" aria-label={t("common.newVersion")} data-hint={t("common.newVersion")} />}
          </button>
        ))}
      </nav>
      <main>
        {tab === "history" ? <HistoryPage first={page.value.conversation} /> : tab === "memory" ? <MemoryPage page={page.value} /> : tab === "skills" ? <SkillsPage /> : <SettingsPage page={page.value} />}
      </main>
    </div>
  );
}

render(<Manager />, document.getElementById("app")!);
