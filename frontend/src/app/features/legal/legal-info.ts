/**
 * Who runs Stonks, as the privacy policy and the terms name them. Fill these in before
 * publishing: the policy must name the data controller and a working contact address.
 */
export const LEGAL_INFO = {
  /** The data controller: a person's full name, or a company with its CVR number. */
  controller: 'Concensur, CVR-nr. [CVR-NUMMER]',
  /** Where people write about their data and the terms. Must receive mail. */
  email: '[KONTAKT-EMAIL]',
  /** When either text last changed in substance (ISO date). */
  updated: '2026-12-19',
};

export type LegalInfo = typeof LEGAL_INFO;
