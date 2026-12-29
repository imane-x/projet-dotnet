"use strict";
(() => {
  const el = document.getElementById("calendar"), dialog = document.getElementById("event-dialog"), form = dialog.querySelector("form"), remind = document.getElementById("reminder-dialog");
  const local = (s, n = 16) => s.slice(0, n), pad = n => String(n).padStart(2, "0");
  const shift = (day, n) => { const d = new Date(day + "T12:00:00"); d.setDate(d.getDate() + n); return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`; };
  const kinds = () => [...document.querySelectorAll("[data-kind]:checked")].map(c => c.dataset.kind).join(",");
  const narrow = matchMedia("(max-width: 640px)").matches;

  const calendar = new FullCalendar.Calendar(el, {
    initialView: narrow ? "timeGridDay" : "dayGridMonth", initialDate: el.dataset.date, firstDay: 1, height: "auto", nowIndicator: true, locale: "en-gb",
    headerToolbar: { left: "prev,next today", center: "title", right: "dayGridMonth,timeGridWeek,timeGridDay" }, buttonText: { today: "Today", month: "Month", week: "Week", day: "Day" },
    slotMinTime: "06:00:00", scrollTime: "08:00:00", dayMaxEvents: 4, editable: true, selectable: true, eventTimeFormat: { hour: "2-digit", minute: "2-digit", hour12: false }, slotLabelFormat: { hour: "2-digit", minute: "2-digit", hour12: false },
    async events(info, ok, fail) {
      try {
        const r = await fetch(`/Calendar/Feed?from=${local(info.startStr, 10)}&to=${local(info.endStr, 10)}&kinds=${kinds()}`, { headers: { Accept: "application/json" } });
        if (!r.ok) throw new Error(); ok(await r.json());
      } catch (e) { bloom.flash("The calendar could not be loaded. Reload the page.", true); fail(e); }
    },
    select(s) { s.allDay ? openForm({ start: `${local(s.startStr, 10)}T09:00`, end: `${shift(local(s.endStr, 10), -1)}T10:00`, allDay: s.end - s.start > 864e5 + 36e5 }) : openForm({ start: local(s.startStr), end: local(s.endStr) }); },
    async eventClick(i) {
      const { kind, id, url } = i.event.extendedProps;
      if (url) { location.href = url; return; }
      if (kind === "event") openEvent(id);
      else {
        const box = document.getElementById("reminder-view"); box.dataset.id = id;
        box.querySelector("h2").textContent = i.event.title; box.querySelector("p").textContent = i.event.start.toLocaleString("en-GB", { dateStyle: "full", timeStyle: "short" }); box.showModal();
      }
    },
    eventDrop: move, eventResize: move
  });
  calendar.render();

  async function move(i) {
    const { kind, id } = i.event.extendedProps, data = { id, kind, start: local(i.event.startStr, 19), allDay: i.event.allDay };
    if (i.event.endStr) data.end = local(i.event.endStr, 19);
    try { bloom.flash((await bloom.post("/Calendar/Move", data)).message); if (kind !== "event") calendar.refetchEvents(); } catch (e) { i.revert(); bloom.flash(e.message, true); }
  }

  const f = n => form.elements[n];
  function setAllDay(on) {
    for (const n of ["start", "end"]) { const v = f(n).value; f(n).type = on ? "date" : "datetime-local"; f(n).value = on ? v.slice(0, 10) : v.length === 10 ? v + (n === "start" ? "T09:00" : "T10:00") : v; }
  }
  function openForm(v = {}) {
    form.reset(); dialog.querySelector(".field-error").textContent = "";
    f("allDay").checked = false; setAllDay(false);
    f("id").value = v.id ?? 0; f("title").value = v.title ?? ""; f("start").value = v.start; f("end").value = v.end; f("location").value = v.location ?? ""; f("description").value = v.description ?? "";
    f("category").value = v.category ?? f("category").options[f("category").options.length - 1].value; f("important").checked = !!v.important; f("reminder").value = v.reminder ?? "";
    if (v.reminder != null && f("reminder").selectedIndex < 0) { f("reminder").add(new Option(`${v.reminder} minutes before`, v.reminder)); f("reminder").value = v.reminder; }
    if (v.allDay) { f("allDay").checked = true; setAllDay(true); }
    dialog.querySelector("h2").textContent = v.id ? "Edit event" : "New event";
    dialog.querySelector("[data-delete]").hidden = !v.id;
    dialog.showModal(); f("title").focus();
  }
  async function openEvent(id) {
    const r = await fetch(`/Calendar/Event/${id}`, { headers: { Accept: "application/json" } });
    if (!r.ok) { bloom.flash("This event no longer exists.", true); calendar.refetchEvents(); return; }
    const e = await r.json();
    // The stored end of an all-day event is the following midnight.
    openForm({ id, title: e.title, start: local(e.start), end: e.isAllDay ? shift(local(e.end, 10), -1) + "T00:00" : local(e.end), allDay: e.isAllDay, location: e.location, description: e.description, category: e.category, important: e.isImportant, reminder: e.reminderMinutesBefore });
  }
  f("allDay").addEventListener("change", e => setAllDay(e.target.checked));
  f("start").addEventListener("change", () => { if (f("end").value <= f("start").value) { const s = f("start").value; f("end").value = f("allDay").checked ? s : `${s.slice(0, 11)}${pad(Math.min(23, +s.slice(11, 13) + 1))}:${+s.slice(11, 13) >= 23 ? "59" : s.slice(14, 16)}`; } });

  form.addEventListener("submit", async e => {
    e.preventDefault(); e.stopPropagation();
    const day = f("allDay").checked, data = { Title: f("title").value, Location: f("location").value, Description: f("description").value, Category: f("category").value, IsAllDay: day, IsImportant: f("important").checked, ReminderMinutesBefore: f("reminder").value, Start: day ? f("start").value + "T00:00" : f("start").value, End: day ? shift(f("end").value, 1) + "T00:00" : f("end").value };
    try { bloom.flash((await bloom.post(`/Calendar/Save/${f("id").value}`, data)).message); dialog.close(); calendar.refetchEvents(); } catch (x) { dialog.querySelector(".field-error").textContent = x.message; }
  });
  dialog.querySelector("[data-delete]").addEventListener("click", async e => {
    const b = e.currentTarget;
    if (!b.dataset.sure) { b.dataset.sure = "1"; b.textContent = "Confirm deletion"; return; }
    try { bloom.flash((await bloom.post(`/Calendar/Delete/${f("id").value}`, {})).message); dialog.close(); calendar.refetchEvents(); } catch (x) { dialog.querySelector(".field-error").textContent = x.message; }
  });
  dialog.addEventListener("close", () => { const b = dialog.querySelector("[data-delete]"); delete b.dataset.sure; b.textContent = "Delete"; });

  remind.querySelector("form").addEventListener("submit", async e => {
    e.preventDefault(); e.stopPropagation();
    const r = e.target.elements;
    try { bloom.flash((await bloom.post("/Calendar/Reminder", { Title: r.title.value, RemindAt: r.at.value })).message); remind.close(); e.target.reset(); calendar.refetchEvents(); } catch (x) { remind.querySelector(".field-error").textContent = x.message; }
  });
  document.querySelector("#reminder-view [data-delete]").addEventListener("click", async () => {
    const box = document.getElementById("reminder-view");
    try { bloom.flash((await bloom.post(`/Calendar/DeleteReminder/${box.dataset.id}`, {})).message); box.close(); calendar.refetchEvents(); } catch (x) { bloom.flash(x.message, true); }
  });
  document.getElementById("new-event").addEventListener("click", () => { const d = local(calendar.view.type === "dayGridMonth" ? el.dataset.today : calendar.view.activeStart.getFullYear() + "-" + pad(calendar.view.activeStart.getMonth() + 1) + "-" + pad(calendar.view.activeStart.getDate()), 10); openForm({ start: `${d}T09:00`, end: `${d}T10:00` }); });
  document.querySelectorAll("[data-kind]").forEach(c => c.addEventListener("change", () => calendar.refetchEvents()));
})();
