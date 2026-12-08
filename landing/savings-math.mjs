// Subscription prices and the license are integer cents. The estimate assumes
// full years of canceled subscriptions at unchanged prices, compared with the license alone.
export const LICENSE_CENTS = 9900;
export function estimateSavings(annualCents) {
  if (!Number.isSafeInteger(annualCents) || annualCents < 0) throw new RangeError("Expected a nonnegative amount in cents");
  return {
    yearOne: annualCents - LICENSE_CENTS,
    yearThree: annualCents * 3 - LICENSE_CENTS,
    yearFive: annualCents * 5 - LICENSE_CENTS,
    breakEvenMonths: annualCents ? Math.ceil(LICENSE_CENTS * 12 / annualCents) : null,
  };
}
