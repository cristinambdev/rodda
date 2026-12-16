// *************************************************************************************************
// home-calendar.js — Renders Home's mini calendar and selected-day agenda from portal event data.
// *************************************************************************************************

// *************************************************************************************************
// Calendar dates
// *************************************************************************************************

// Builds a date-only key to match the dates printed on portal event cards without shifting them.
/**
 * @param {Date} date
 * @returns {string}
 */
function homeCalendarDateKey(date) {
  const month = String(date.getMonth() + 1).padStart(2, "0");
  const day = String(date.getDate()).padStart(2, "0");
  return `${String(date.getFullYear()).padStart(4, "0")}-${month}-${day}`;
}

/********************************************************************************/

// *************************************************************************************************
// Calendar grid and selected-day agenda
// *************************************************************************************************

// Uses the same signed-in event feed as Upcoming Events so hidden events don't appear here.
/** @returns {void} */
function initHomeCalendar() {
  const root = document.querySelector("[data-home-calendar]");
  const agenda = document.querySelector("[data-calendar-agenda]");
  if (!root || !agenda) return;

  const grid = root.querySelector(".calendar-mini-grid");
  const monthLabel = root.querySelector(".calendar-mini-month");
  const dayHeading = agenda.querySelector("#calendar-day-heading");
  const dayPrefix = agenda.querySelector("[data-calendar-day-prefix]");
  const dayLabel = agenda.querySelector("[data-calendar-day-date]");
  const dayStatus = agenda.querySelector("[data-calendar-day-status]");
  const dayList = agenda.querySelector("[data-home-today-events]");

  // Mount the JS-only control here so a still-running server can keep serving its compiled view.
  let todayButton = agenda.querySelector("[data-calendar-today]");
  if (!todayButton) {
    const header = document.createElement("div");
    header.className = "home-calendar-agenda-header";
    todayButton = document.createElement("button");
    todayButton.type = "button";
    todayButton.className = "btn home-calendar-today";
    todayButton.dataset.calendarToday = "";
    todayButton.hidden = true;
    dayHeading.before(header);
    header.append(dayHeading, todayButton);
  }
  todayButton.textContent = "Today";
  dayHeading.tabIndex = -1;

  const today = new Date();
  const todayKey = homeCalendarDateKey(today);
  const todayMonth = new Date(today.getFullYear(), today.getMonth(), 1);
  let visibleMonth = todayMonth;
  let selectedKey = todayKey;
  let agendaRequest = 0;
  const monthFormat = new Intl.DateTimeFormat("en", { month: "long", year: "numeric" });
  const dayFormat = new Intl.DateTimeFormat("en", { dateStyle: "long" });
  const eventsByDate = new Map();
  for (const event of typeof EVENTS === "undefined" ? [] : EVENTS) {
    if (!event.id || !event.eventDateIso) continue;
    if (!eventsByDate.has(event.eventDateIso)) eventsByDate.set(event.eventDateIso, []);
    eventsByDate.get(event.eventDateIso).push(event);
  }

  // Uses a Monday offset to keep numbered dates aligned with the weekday headings in the view.
  /** @returns {void} */
  function renderMonth() {
    monthLabel.textContent = monthFormat.format(visibleMonth);
    const year = visibleMonth.getFullYear();
    const month = visibleMonth.getMonth();
    const daysInMonth = new Date(year, month + 1, 0).getDate();
    const leadingBlanks = (visibleMonth.getDay() + 6) % 7;
    const cells = document.createDocumentFragment();

    for (let i = 0; i < leadingBlanks; i++) {
      const blank = document.createElement("span");
      blank.className = "calendar-mini-day calendar-mini-day-empty";
      blank.setAttribute("aria-hidden", "true");
      cells.append(blank);
    }

    for (let day = 1; day <= daysInMonth; day++) {
      const date = new Date(year, month, day);
      const key = homeCalendarDateKey(date);
      const count = eventsByDate.get(key)?.length ?? 0;
      const button = document.createElement("button");
      button.type = "button";
      button.className = "calendar-mini-day";
      button.dataset.calendarDay = day;
      button.textContent = day;
      button.classList.toggle("selected", key === selectedKey);
      button.setAttribute("aria-pressed", String(key === selectedKey));
      const eventLabel = count ? `, ${count} ${count === 1 ? "event" : "events"}` : "";
      button.setAttribute("aria-label", dayFormat.format(date) + eventLabel);
      if (key === todayKey) button.setAttribute("aria-current", "date");
      if (count) {
        const star = document.createElement("span");
        star.className = "calendar-mini-star";
        star.textContent = "★";
        star.setAttribute("aria-hidden", "true");
        button.append(star);
      }
      cells.append(button);
    }
    grid.replaceChildren(cells);
  }

  /********************************************************************************/

  // Offers a reset if either the agenda date or the month being browsed is away from today.
  /** @returns {void} */
  function updateTodayButton() {
    todayButton.hidden = selectedKey === todayKey && visibleMonth.getTime() === todayMonth.getTime();
  }

  /********************************************************************************/

  // Keeps card order stable and ignores old responses when a user selects another day before loading finishes.
  /**
   * @param {Date} date
   * @returns {Promise<void>}
   */
  async function renderAgenda(date) {
    const request = ++agendaRequest;
    const isToday = selectedKey === todayKey;
    const events = [...(eventsByDate.get(selectedKey) ?? [])];
    events.sort(compareCalendarEventTimes);

    updateTodayButton();
    dayPrefix.textContent = isToday ? "Today, " : "";
    dayLabel.textContent = dayFormat.format(date);
    dayList.replaceChildren();
    dayList.hidden = true;
    dayStatus.hidden = false;
    dayStatus.textContent = isToday ? "No events today." : "No events on this date.";
    if (!events.length) return;

    dayStatus.textContent = "Loading events…";
    const cards = await Promise.allSettled(events.map(loadCalendarEventCard));
    if (request !== agendaRequest) return;

    let failed = false;
    for (const card of cards) {
      if (card.status !== "fulfilled" || !card.value.trim()) {
        failed = true;
        continue;
      }
      const item = document.createElement("li");
      item.className = "home-today-events-item";
      item.innerHTML = card.value;
      dayList.append(item);
    }
    dayList.hidden = !dayList.children.length;
    dayStatus.textContent = failed ? "Some events could not be loaded." : "";
    dayStatus.hidden = !failed;
  }

  /********************************************************************************/

  // Leaves the chosen day in the agenda until a date is explicitly selected in the new month.
  /**
   * @param {MouseEvent} event
   * @returns {void}
   */
  function navigateMonth(event) {
    const control = event.target.closest("[data-calendar-step]");
    if (!control) return;
    visibleMonth = new Date(visibleMonth.getFullYear(), visibleMonth.getMonth() + Number(control.dataset.calendarStep), 1);
    renderMonth();
    updateTodayButton();
  }

  /********************************************************************************/

  // Updates selection in place so the clicked day retains keyboard focus.
  /**
   * @param {MouseEvent} event
   * @returns {void}
   */
  function selectDay(event) {
    const button = event.target.closest("[data-calendar-day]");
    if (!button) return;
    const date = new Date(visibleMonth.getFullYear(), visibleMonth.getMonth(), Number(button.dataset.calendarDay));
    selectedKey = homeCalendarDateKey(date);
    const previous = grid.querySelector(".selected");
    previous?.classList.remove("selected");
    previous?.setAttribute("aria-pressed", "false");
    button.classList.add("selected");
    button.setAttribute("aria-pressed", "true");
    renderAgenda(date);
  }

  /********************************************************************************/

  // Restores both views together and keeps focus in the agenda as the reset button disappears.
  /** @returns {void} */
  function returnToToday() {
    const shouldRestoreFocus = document.activeElement === todayButton;
    visibleMonth = todayMonth;
    selectedKey = todayKey;
    renderMonth();
    renderAgenda(today);
    if (shouldRestoreFocus) dayHeading.focus({ preventScroll: true });
  }

  /********************************************************************************/

  root.addEventListener("click", navigateMonth);
  grid.addEventListener("click", selectDay);
  todayButton.addEventListener("click", returnToToday);
  renderMonth();
  renderAgenda(today);
}

/********************************************************************************/

// Orders events within a day using the same 24-hour time shown on event cards.
/**
 * @param {{ eventTime24: string }} a
 * @param {{ eventTime24: string }} b
 * @returns {number}
 */
function compareCalendarEventTimes(a, b) {
  return a.eventTime24.localeCompare(b.eventTime24);
}

/********************************************************************************/

// Reuses the authorized event card endpoint so agenda details stay consistent with the events list.
/**
 * @param {{ id: string }} event
 * @returns {Promise<string>}
 */
async function loadCalendarEventCard(event) {
  return fetchHorizontalEventCardHtml(event.id);
}

/********************************************************************************/

document.addEventListener("DOMContentLoaded", initHomeCalendar);
