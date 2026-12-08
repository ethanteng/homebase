// The comparison is illustrative; never sends the entered amount to analytics.
const input = document.getElementById("monthly-spend");
if (input) {
  const fmt = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" });
  const annual = document.getElementById("annual-spend"), savings = document.getElementById("year-saving"), breakEven = document.getElementById("break-even");
  const update = () => {
    const monthly = Math.max(0, Math.min(100000, Number(input.value) || 0));
    const bill = Math.round(monthly * 1200) / 100;
    const net = bill - 99;
    annual.textContent = fmt.format(bill) + " per year";
    savings.textContent = fmt.format(Math.abs(net)) + (net >= 0 ? " saved in year one" : " more in year one");
    breakEven.textContent = monthly ? "Break-even in about " + Math.ceil(99 / monthly).toLocaleString("en-US") + (Math.ceil(99 / monthly) === 1 ? " month." : " months.") : "No subscription savings selected.";
  };
  input.addEventListener("input", update);
  update();
}
