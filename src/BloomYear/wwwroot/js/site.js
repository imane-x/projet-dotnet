"use strict";
(() => {
  const $ = (s, r = document) => r.querySelector(s), $$ = (s, r = document) => [...r.querySelectorAll(s)];
  const csrf = () => $('meta[name="csrf"]')?.content ?? "";

  window.bloom = {
    flash(message, error) {
      const box = $("#flash"), div = document.createElement("div");
      div.className = "flash" + (error ? " error" : "");
      const text = document.createElement("span"); text.textContent = message;
      const close = document.createElement("button"); close.type = "button"; close.setAttribute("aria-label", "Dismiss"); close.innerHTML = '<i class="bi bi-x-lg"></i>';
      close.onclick = () => div.remove();
      div.append(text, close); box.append(div);
      if (!error) setTimeout(() => div.remove(), 6000);
    },
    // POST that returns JSON; throws an Error with the server's message.
    async post(url, data) {
      const r = await fetch(url, { method: "POST", headers: { "X-CSRF-TOKEN": csrf(), Accept: "application/json" }, body: new URLSearchParams(data) });
      if (r.status === 401) { location.reload(); throw new Error("Your session has ended. Sign in again."); }
      const body = await r.json().catch(() => ({}));
      if (!r.ok) throw new Error(body.message || (r.status === 404 ? "This record no longer exists." : "The change could not be saved. Try again."));
      return body;
    }
  };

  // ---- forms ----
  const busy = (form, button) => {
    form.classList.add("busy");
    if (button?.classList.contains("btn") && !$(".spinner-border", button)) button.insertAdjacentHTML("afterbegin", '<span class="spinner-border" aria-hidden="true"></span>');
  };
  const ready = form => { form.classList.remove("busy"); $$(".spinner-border", form).forEach(s => s.remove()); };

  // Sends the form in the background and swaps the page content, so the scroll position is kept.
  async function sendAsync(form, button) {
    busy(form, button);
    try {
      const data = new FormData(form);
      if (button?.name) data.append(button.name, button.value);
      const r = await fetch(form.action, { method: "POST", body: new URLSearchParams(data), headers: { Accept: "text/html" } });
      const doc = new DOMParser().parseFromString(await r.text(), "text/html"), main = $("#main", doc);
      if (!main) { location.href = r.url; return; }
      if (!r.ok) { ready(form); bloom.flash(r.status === 404 ? "This record no longer exists. Reload the page." : "The change could not be saved. Try again.", true); return; }
      const focus = button?.id;
      $("#main").replaceWith(document.adoptNode(main));
      if (new URL(r.url).pathname !== location.pathname) { history.pushState(null, "", r.url); document.title = doc.title; scrollTo(0, 0); }
      init();
      if (focus) document.getElementById(focus)?.focus({ preventScroll: true });
    } catch { ready(form); bloom.flash("No connection to the server. Check your network and try again.", true); }
  }

  document.addEventListener("submit", e => {
    const form = e.target, button = e.submitter;
    if (form.method === "dialog") return;
    const question = button?.dataset.confirm ?? form.dataset.confirm;
    if (question && !form.dataset.confirmed) {
      e.preventDefault();
      const d = $("#confirm");
      $("p", d).textContent = question;
      $("[value=ok]", d).textContent = button?.dataset.confirmButton ?? form.dataset.confirmButton ?? "Delete";
      d.returnValue = ""; // Escape keeps the previous value otherwise
      d.onclose = () => { if (d.returnValue === "ok") { form.dataset.confirmed = "1"; form.requestSubmit(button); delete form.dataset.confirmed; } };
      d.showModal();
      return;
    }
    if (window.jQuery && jQuery(form).data("validator") && !jQuery(form).valid()) return;
    if (form.dataset.async !== undefined) { e.preventDefault(); if (!form.classList.contains("busy")) sendAsync(form, button); return; }
    if (e.defaultPrevented) return;
    if (form.method === "post") busy(form, button);
  });
  addEventListener("pageshow", () => $$("form.busy").forEach(ready));

  document.addEventListener("click", e => {
    const open = e.target.closest("[data-dialog]");
    if (open) {
      const d = $(open.dataset.dialog);
      // data-set='{"input name": "value"}' fills the dialog for the clicked record.
      if (open.dataset.set) for (const [k, v] of Object.entries(JSON.parse(open.dataset.set))) {
        if (k === "action") $("form", d).action = v;
        else if (k.startsWith("#")) $(k, d).textContent = v;
        else for (const i of $$(`[name="${k}"]`, d)) i.value = v;
      }
      d.showModal();
    }
    if (e.target.closest("[data-close]")) e.target.closest("dialog")?.close();
    if (e.target instanceof HTMLDialogElement && e.target.id !== "confirm") e.target.close();
    const add = e.target.closest("[data-add-window]"); if (add) addWindow(add.dataset.addWindow);
    if (e.target.closest("[data-remove-row]")) { e.target.closest("[data-row]").remove(); numberWindows(); }
  });
  document.addEventListener("change", e => {
    if (e.target.matches("[data-autosubmit]")) e.target.form.requestSubmit();
    if (e.target.matches("[data-switch]")) applySwitches();
    if (e.target.matches("[data-goal-select]")) filterMilestones();
  });

  // ---- conditional fields: data-show="FieldName=Value" ----
  function applySwitches() {
    for (const el of $$("[data-show]")) {
      const [name, value] = el.dataset.show.split("="), input = $(`[data-switch][name="${name}"]`);
      el.hidden = input?.value !== value;
    }
  }
  function filterMilestones() {
    const goal = $("[data-goal-select]"), list = $("[data-milestone-select]");
    if (!goal || !list) return;
    let any = false;
    for (const o of list.options) { if (!o.value) continue; const ok = o.dataset.goal === goal.value; o.hidden = o.disabled = !ok; any ||= ok; if (!ok && o.selected) list.value = ""; }
    list.closest(".field").hidden = !any;
  }

  // ---- availability editor ----
  function addWindow(day) {
    const row = $("#window-template").content.firstElementChild.cloneNode(true);
    $("[data-day]", row).value = day;
    $(`[data-windows="${day}"]`).append(row);
    numberWindows();
    $("input[type=time]", row).focus();
  }
  function numberWindows() { $$("[data-windows] [data-row]").forEach((r, i) => $$("[data-field]", r).forEach(f => f.name = `Rows[${i}].${f.dataset.field}`)); }

  // ---- charts ----
  const colors = ["#1f7a4d", "#c4893a"];
  function charts() {
    if (!window.Chart) return;
    Chart.defaults.font.family = 'Figtree, "Segoe UI", sans-serif'; Chart.defaults.color = "#5d6b62"; Chart.defaults.font.size = 12;
    for (const canvas of $$("canvas[data-chart]")) {
      if (Chart.getChart(canvas)) continue;
      const c = JSON.parse(canvas.dataset.chart), horizontal = c.type === "hbar", line = c.type === "line", many = c.series.length > 1;
      const show = v => c.unit === "%" ? v + "%" : c.unit ? new Intl.NumberFormat("en-GB", { style: "currency", currency: c.unit }).format(v) : String(v);
      const value = { beginAtZero: true, max: c.max ?? undefined, grid: { color: "#ece8db" }, border: { display: false }, ticks: { precision: 0, maxTicksLimit: 5, callback: v => c.unit === "%" ? v + "%" : v.toLocaleString("en-GB") } };
      const label = { grid: { display: false }, border: { color: "#cfcab9" }, ticks: { autoSkip: !horizontal, maxRotation: 0, callback(i) { const t = String(this.getLabelForValue(i)); return horizontal && t.length > 24 ? t.slice(0, 23) + "…" : t; } } };
      new Chart(canvas, {
        type: line ? "line" : "bar",
        data: { labels: c.labels, datasets: c.series.map((s, i) => ({ label: s.name, data: s.values, backgroundColor: colors[i], borderColor: line ? colors[i] : "#fffefb", borderWidth: line || many ? 2 : 0, borderRadius: line ? 0 : 4, maxBarThickness: horizontal ? 16 : 30, pointRadius: 4, pointHoverRadius: 6, tension: 0 })) },
        options: {
          maintainAspectRatio: false, indexAxis: horizontal ? "y" : "x", animation: matchMedia("(prefers-reduced-motion: reduce)").matches ? false : { duration: 400 },
          interaction: { mode: "index", intersect: false, axis: horizontal ? "y" : "x" },
          plugins: { legend: { display: many, align: "start", labels: { boxWidth: 12, boxHeight: 12 } }, tooltip: { backgroundColor: "#294536", padding: 10, callbacks: { label: t => ` ${t.dataset.label}: ${show(horizontal ? t.parsed.x : t.parsed.y)}` } } },
          scales: horizontal ? { x: value, y: label } : { x: label, y: value }
        }
      });
    }
  }

  // ---- landing: try the reality check ----
  function tryIt() {
    const box = $("[data-try]"); if (!box) return;
    const need = $("[name=need]", box), have = $("[name=have]", box);
    const draw = () => {
      const n = +need.value, h = +have.value, top = Math.max(n, h, 1);
      $("[data-need]", box).textContent = `${n} h`; $("[data-have]", box).textContent = `${h} h`;
      $(".used", box).style.width = 100 * Math.min(n, h) / top + "%";
      const x = $(".extra", box); x.style.left = 100 * h / top + "%"; x.style.width = 100 * Math.max(0, n - h) / top + "%";
      $(".mark", box).style.left = `calc(${100 * h / top}% - 3px)`;
      $(".verdict", box).textContent = n > h ? `Your current schedule requires ${n} h, but you only have ${h} available. Consider rescheduling some lower-priority tasks.` : n === h ? `It fits, with no margin. One surprise is enough to break this week.` : `Your plan is realistic. You keep ${h - n} h of margin.`;
    };
    box.addEventListener("input", draw); draw();
  }

  async function countUnread() {
    if (!$("[data-unread]") || document.hidden) return;
    try { const r = await fetch("/Notifications/Count", { headers: { Accept: "application/json" } }); if (r.ok) { const { unread } = await r.json(); $$("[data-unread]").forEach(b => b.textContent = unread ? (unread > 99 ? "99+" : unread) : ""); } } catch { /* next minute */ }
  }

  function init() {
    applySwitches(); filterMilestones(); charts(); tryIt();
    $$("#flash .flash:not(.error)").forEach(f => setTimeout(() => f.remove(), 6000));
    $$("#flash .flash button").forEach(b => b.onclick = () => b.parentElement.remove());
    if (window.jQuery?.validator?.unobtrusive) jQuery.validator.unobtrusive.parse(document);
    const chat = $(".chat"); if (chat?.lastElementChild) chat.lastElementChild.scrollIntoView({ block: "nearest" });
  }
  // Hidden fields must not block a form.
  if (window.jQuery?.validator) jQuery.validator.setDefaults({ ignore: ":hidden" });
  const tz = $("[name=TimeZoneId][type=hidden]"); if (tz) tz.value = Intl.DateTimeFormat().resolvedOptions().timeZone;
  init();
  setInterval(countUnread, 60000);
  addEventListener("popstate", () => location.reload());
})();
