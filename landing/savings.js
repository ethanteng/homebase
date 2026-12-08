import { estimateSavings } from "./savings-math.mjs";

const picker = document.getElementById("savings");
if (picker) {
  const plans = [...picker.querySelectorAll("input[data-annual-cents]")];
  const clear = document.getElementById("savings-clear");
  const fmt = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" });
  const dollars = cents => fmt.format(Math.abs(cents) / 100);
  const set = (id, text) => { document.getElementById(id).textContent = text; };
  const update = () => {
    const selected = plans.filter(plan => plan.checked);
    clear.disabled = selected.length === 0;
    if (!selected.length) {
      set("savings-period", "Potential savings over 3 years");
      set("savings-total", "—");
      set("savings-message", "Select a subscription to see your potential savings.");
      set("annual-spend", "—");
      set("year-saving-label", "First-year savings");
      set("year-saving", "—");
      set("five-year-label", "Five-year savings");
      set("five-year-saving", "—");
      return;
    }
    const annual = selected.reduce((sum, plan) => sum + Number(plan.dataset.annualCents), 0);
    const { yearOne, yearThree, yearFive, breakEvenMonths } = estimateSavings(annual);
    set("savings-period", yearThree < 0 ? "Additional cost over 3 years" : "Potential savings over 3 years");
    set("savings-total", dollars(yearThree));
    set("annual-spend", dollars(annual));
    set("year-saving-label", yearOne < 0 ? "First-year additional cost" : "First-year savings");
    set("year-saving", dollars(yearOne));
    set("five-year-label", yearFive < 0 ? "Five-year additional cost" : "Five-year savings");
    set("five-year-saving", dollars(yearFive));
    set("savings-message", annual > 0
      ? "Break even in about " + breakEvenMonths.toLocaleString("en-US") + (breakEvenMonths === 1 ? " month." : " months.")
      : "Select a subscription to see your potential savings.");
  };
  plans.forEach(plan => plan.addEventListener("change", update));
  clear.addEventListener("click", () => { plans.forEach(plan => { plan.checked = false; }); update(); plans[0]?.focus(); });
  window.addEventListener("pageshow", update);
  update();
}
