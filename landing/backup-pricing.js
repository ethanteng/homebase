// "Add backup": the size and how often to pay, chosen in a dialog, then on to Stripe. The prices are
// the ones in the page's table, so there's one place to change them. Without this script the button
// goes to the help page's section on backup.
const add = document.querySelector("#add-backup");
const dialog = document.querySelector(".add-backup");
const prices = [...document.querySelectorAll(".price-list tbody tr")].map((row) => {
  const [month, year] = [...row.querySelectorAll("td")].map((cell) => cell.textContent.trim());
  return { month, year };
});

if (add && dialog?.showModal && prices.length) {
  const form = dialog.querySelector("form");
  const tb = form.elements.namedItem("tb");
  const size = form.querySelector("output");
  const [price, saving] = form.querySelectorAll(".add-price > *");
  const steps = [...form.querySelectorAll("[data-step]")];

  const show = () => {
    const { month, year } = prices[tb.value - 1];
    const yearly = form.elements.namedItem("billed").value === "year";
    size.textContent = `${tb.value} TB`;
    price.textContent = yearly ? `${year} a year` : `${month} a month`;
    saving.textContent = yearly ? "2 months free" : `or ${year} a year`;
    for (const step of steps) step.setAttribute("aria-disabled", String(!prices[Number(tb.value) + Number(step.dataset.step) - 1]));
  };

  for (const step of steps) {
    step.addEventListener("click", () => {
      const next = Number(tb.value) + Number(step.dataset.step);
      if (prices[next - 1]) tb.value = next;
      show();
    });
  }
  form.addEventListener("change", show);
  add.addEventListener("click", (event) => {
    event.preventDefault();
    show();
    dialog.showModal();
  });
  dialog.querySelector(".add-close").addEventListener("click", () => dialog.close());
  // A click on the backdrop lands on the dialog itself.
  dialog.addEventListener("click", (event) => { if (event.target === dialog) dialog.close(); });
}
