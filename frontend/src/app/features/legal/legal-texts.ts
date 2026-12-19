import { Lang } from '../../core/i18n/translations';
import { LegalInfo } from './legal-info';

/** A paragraph, or a bulleted list. */
export type LegalBlock = string | { list: string[] };

export interface LegalSection {
  heading: string;
  body: LegalBlock[];
}

export interface LegalDoc {
  title: string;
  /** A short plain-language summary shown above the full text. */
  summary: string[];
  sections: LegalSection[];
}

export type LegalKind = 'privacy' | 'terms';

/**
 * The privacy policy and terms of use. They describe what the app actually does, so keep
 * them in step with it: a new kind of data, a new service that receives data, or a new
 * cookie belongs here too (and then bump LEGAL_INFO.updated).
 */
export const LEGAL_TEXTS: Record<Lang, Record<LegalKind, (i: LegalInfo) => LegalDoc>> = {
  da: {
    privacy: (i) => ({
      title: 'Privatlivspolitik',
      summary: [
        'Vi gemmer kun det, der skal til for at Stonks virker: din login-e-mail og de tal, du selv lægger ind.',
        'Vi sælger aldrig dine oplysninger, og der er ingen reklamer, analyseværktøjer eller sporingscookies.',
        'Du kan slette din konto og alle dine data selv under Din konto, når som helst.',
      ],
      sections: [
        {
          heading: 'Dataansvarlig',
          body: [
            `${i.controller} er dataansvarlig for behandlingen af dine personoplysninger i Stonks. Du kan altid skrive til ${i.email}, hvis du har spørgsmål til, hvordan vi behandler dine oplysninger.`,
          ],
        },
        {
          heading: 'Hvilke oplysninger vi behandler',
          body: [
            {
              list: [
                'Kontooplysninger: din e-mailadresse, dit navn, hvis du logger ind med Google, et internt bruger-id fra login-tjenesten, den login-metode du sidst brugte, hvornår kontoen blev oprettet, og hvornår du sidst brugte appen (til nærmeste time).',
                'Oplysninger du selv lægger ind: konti og saldi, køb og salg af værdipapirer (også dem du importerer fra Nordnet eller Saxo), boliger, vurderinger og lån, dit mål, fremtidsscenarier, skatteindstillinger og, hvis du vælger det, din fødselsdato. Når du importerer en fil, gemmer vi handlerne og eventuelt depotets nummer, så næste import havner på samme konto. Selve filen gemmer vi ikke.',
                'Forbundne apps: forbinder du Stonks til en AI-assistent, fx Claude, gemmer vi appens navn, hvornår den blev forbundet og sidst brugt, og adgangsnøglerne i hashet form.',
                'Tekniske oplysninger: når du bruger siden, logger vores hostingudbyder blandt andet IP-adresse, browser, tidspunkt og den side, du bad om.',
              ],
            },
            'Vi beder aldrig om dit CPR-nummer eller om login til din bank eller dit depot, og Stonks har ingen adgang til dine konti andre steder.',
          ],
        },
        {
          heading: 'Hvorfor, og med hvilken ret',
          body: [
            {
              list: [
                'For at levere tjenesten: oprette din konto, gemme og vise dine tal og regne overblik, afkast, skat og prognoser ud. Grundlaget er vores aftale med dig (databeskyttelsesforordningens artikel 6, stk. 1, litra b).',
                'For at holde tjenesten kørende og sikker: logs bruges til fejlfinding, til at måle svartider og til at opdage og stoppe misbrug. Grundlaget er vores legitime interesse i en stabil og sikker tjeneste (artikel 6, stk. 1, litra f).',
                'For at udvikle tjenesten: administratoren ser en brugerliste med e-mail, navn, login-metode, fødselsdato, oprettelse og seneste brug, og samlede tal som antal brugere og hvor mange der er kommet i gang. Beløb vises aldrig der. Grundlaget er legitim interesse (artikel 6, stk. 1, litra f).',
                'For at sende de e-mails, login kræver: loginlinks, bekræftelse af e-mail og nulstilling af adgangskode. Vi sender ingen nyhedsbreve eller markedsføring.',
              ],
            },
            'Vi kigger ikke i dine tal. Vi åbner kun dine data, hvis du selv beder om hjælp, hvis det er nødvendigt for at rette en fejl, eller hvis loven kræver det.',
          ],
        },
        {
          heading: 'Hvem der får adgang',
          body: [
            'Vi sælger og udlejer aldrig dine oplysninger. Disse leverandører behandler dem på vores vegne, som databehandlere:',
            {
              list: [
                'Google Cloud og Firebase (Google): kører appen i Belgien, står for login og afsender login-e-mails, og opbevarer logs.',
                'Neon: databasen, som ligger i Frankfurt, Tyskland.',
              ],
            },
            'Forbinder du selv en AI-assistent, sender Stonks de oplysninger, assistenten beder om, til den tjeneste. Den er selv dataansvarlig for det, den modtager, og dens egen privatlivspolitik gælder. Du kan afbryde forbindelsen under Din konto.',
            'Kurser henter vi fra Yahoo Finance, valutakurser fra Den Europæiske Centralbank via frankfurter.dev, og positivlisten fra skat.dk. Til dem sender vi kun symboler og valutakoder, aldrig oplysninger om dig.',
          ],
        },
        {
          heading: 'Overførsel uden for EU',
          body: [
            'Google og Neon er amerikanske virksomheder, og Googles login-tjeneste kan behandle oplysninger i USA. Sker det, foregår overførslen på grundlag af EU-Kommissionens afgørelse om EU-U.S. Data Privacy Framework eller Kommissionens standardkontraktbestemmelser.',
          ],
        },
        {
          heading: 'Hvor længe vi gemmer oplysningerne',
          body: [
            {
              list: [
                'Din konto og dine tal gemmes, så længe du har en konto. Vi sletter ikke inaktive konti automatisk; begynder vi på det, får du besked først.',
                'Sletter du kontoen under Din konto, slettes dine data i databasen og dit login med det samme.',
                'Databasens automatiske sikkerhedskopier og en testkopi, vi bruger til at afprøve nye versioner, kan indeholde oplysninger fra før en sletning, indtil de næste gang bliver overskrevet. De bruges ikke til andet.',
                'Logs slettes automatisk efter 30 dage.',
              ],
            },
          ],
        },
        {
          heading: 'Dine rettigheder',
          body: [
            'Du har ret til at få indsigt i de oplysninger, vi har om dig, få forkerte oplysninger rettet, få dem slettet, få behandlingen begrænset, få dine oplysninger udleveret i et almindeligt format (dataportabilitet) og gøre indsigelse mod behandling, der bygger på vores legitime interesse.',
            `Det meste kan du selv i appen: rette og slette dine tal, og slette hele kontoen under Din konto. Ellers skriv til ${i.email}, så svarer vi inden for en måned.`,
            'Er du utilfreds med, hvordan vi behandler dine oplysninger, kan du klage til Datatilsynet, Carl Jacobsens Vej 35, 2500 Valby, dt@datatilsynet.dk, datatilsynet.dk.',
          ],
        },
        {
          heading: 'Cookies og lagring i din browser',
          body: [
            'Stonks bruger ingen cookies til statistik, reklame eller sporing, og ingen tredjepart sætter cookies via siden. Det, der gemmes i din browser, er kun det, funktionerne skal bruge:',
            {
              list: [
                'Cookien firecalc.lang husker, om du har valgt dansk eller engelsk (gemmes i et år).',
                'Browserens lokale lager husker dine valg, fx tallene i beregneren, valuta og om boligen tæller med i overblikket, og din e-mail, mens du venter på et loginlink.',
                'Firebase gemmer din login-session i browseren, så du forbliver logget ind, til du logger ud.',
              ],
            },
          ],
        },
        {
          heading: 'Sikkerhed',
          body: [
            'Al trafik er krypteret med HTTPS. Dine data kan kun hentes, når du er logget ind, og hver brugers data holdes adskilt. Adgangsnøgler til forbundne apps gemmes kun i hashet form, og adgang til drift og database er begrænset til den dataansvarlige.',
          ],
        },
        {
          heading: 'Ændringer',
          body: [
            'Vi opdaterer politikken, når appen ændrer sig. Datoen øverst viser seneste ændring, og større ændringer fortæller vi om i appen.',
          ],
        },
      ],
    }),

    terms: (i) => ({
      title: 'Vilkår for brug',
      summary: [
        'Stonks er gratis og leveres, som den er.',
        'Tallene er skøn, ikke økonomisk rådgivning, og kurser og skat kan være forkerte.',
        'Dine data er dine, og du kan slette dem når som helst.',
      ],
      sections: [
        {
          heading: 'Om Stonks',
          body: [
            `Stonks er et gratis værktøj til at få overblik over din egen økonomi og regne på fremtiden. Tjenesten drives af ${i.controller}. Når du opretter en konto eller logger ind, accepterer du disse vilkår.`,
          ],
        },
        {
          heading: 'Din konto',
          body: [
            {
              list: [
                'Du skal være mindst 18 år.',
                'En konto er til én person og dennes egen økonomi.',
                'Du skal passe på dit login og give os besked, hvis du tror, andre har fået adgang.',
              ],
            },
          ],
        },
        {
          heading: 'Ikke økonomisk rådgivning',
          body: [
            'Beregninger, prognoser, FIRE-tal, skatteberegninger og afkast i Stonks er skøn, der bygger på dine egne tal og på antagelser som et fast afkast. De er ikke investerings-, skatte-, pensions- eller juridisk rådgivning, og fremtidigt afkast kan blive helt anderledes.',
            'Brug ikke Stonks som eneste grundlag for økonomiske beslutninger. Din skat opgøres af Skattestyrelsen, og ved større beslutninger bør du tale med en rådgiver.',
          ],
        },
        {
          heading: 'Data fra andre',
          body: [
            'Kurser, valutakurser og positivlisten hentes fra Yahoo Finance, Den Europæiske Centralbank og skat.dk. De kan være forsinkede, mangelfulde eller forkerte. Import fra Nordnet og Saxo kan holde op med at virke, når de ændrer deres filer.',
            'Stonks har ingen tilknytning til Nordnet, Saxo, Yahoo, Skattestyrelsen eller andre, appen henter data fra eller kan importere fra.',
          ],
        },
        {
          heading: 'Dine data',
          body: [
            'Du ejer de oplysninger, du lægger i Stonks. Vi bruger dem kun til at levere tjenesten, som beskrevet i privatlivspolitikken, og du kan rette eller slette dem når som helst.',
          ],
        },
        {
          heading: 'Rimelig brug',
          body: [
            'Du må ikke forsøge at få adgang til andres data, belaste eller forstyrre tjenesten, omgå sikkerheden, bruge automatiske værktøjer til at hente data i stor stil, eller bruge Stonks til noget ulovligt.',
            `Finder du et sikkerhedshul, så skriv til ${i.email}. Det sætter vi pris på.`,
          ],
        },
        {
          heading: 'Drift og ændringer',
          body: [
            'Vi gør os umage, men lover ikke, at Stonks altid er tilgængelig eller fejlfri. Vi kan ændre, tilføje og fjerne funktioner.',
            'Lukker vi tjenesten, varsler vi det mindst 30 dage før, så du kan nå at gemme dine tal.',
          ],
        },
        {
          heading: 'Ansvar',
          body: [
            'Stonks leveres, som den er, uden garanti af nogen art. I det omfang loven tillader det, er vi ikke ansvarlige for tab, herunder økonomiske tab, der skyldes brug af Stonks, regnefejl, forkerte kurser, tabte data eller nedetid.',
            'Begrænsningen gælder ikke, hvis vi har handlet forsætligt eller groft uagtsomt, og den indskrænker ikke de rettigheder, du har som forbruger efter dansk lov.',
          ],
        },
        {
          heading: 'Opsigelse',
          body: [
            'Du kan stoppe når som helst ved at slette din konto under Din konto. Vi kan lukke en konto, der bryder vilkårene, som regel efter at have skrevet til dig først.',
          ],
        },
        {
          heading: 'Ændringer af vilkårene',
          body: [
            'Ændrer vi vilkårene væsentligt, fortæller vi det i appen, før de træder i kraft. Bruger du Stonks derefter, gælder de nye vilkår.',
          ],
        },
        {
          heading: 'Lovvalg og kontakt',
          body: [
            'Vilkårene er underlagt dansk ret, og tvister afgøres ved de danske domstole.',
            `Spørgsmål til vilkårene kan sendes til ${i.email}.`,
          ],
        },
      ],
    }),
  },

  en: {
    privacy: (i) => ({
      title: 'Privacy policy',
      summary: [
        'We keep only what Stonks needs to work: your sign-in email and the numbers you enter yourself.',
        'We never sell your data, and there are no ads, analytics tools or tracking cookies.',
        'You can delete your account and all your data yourself under Your account, at any time.',
      ],
      sections: [
        {
          heading: 'Data controller',
          body: [
            `${i.controller} is the data controller for the personal data processed in Stonks. You can always write to ${i.email} with questions about how we handle your data.`,
          ],
        },
        {
          heading: 'What we process',
          body: [
            {
              list: [
                'Account details: your email address, your name if you sign in with Google, an internal user id from the sign-in service, the sign-in method you last used, when the account was created, and when you last used the app (to the nearest hour).',
                'What you enter yourself: accounts and balances, purchases and sales of securities (including those imported from Nordnet or Saxo), homes, valuations and loans, your goal, future scenarios, tax settings and, if you choose to, your date of birth. When you import a file we keep the trades and, if present, the account number so the next import lands in the same account. We do not keep the file itself.',
                'Connected apps: if you connect Stonks to an AI assistant such as Claude, we keep the app’s name, when it was connected and last used, and its access keys in hashed form.',
                'Technical data: when you use the site, our hosting provider logs your IP address, browser, the time and the page you requested, among other things.',
              ],
            },
            'We never ask for your national ID number or for the login to your bank or broker, and Stonks has no access to your accounts elsewhere.',
          ],
        },
        {
          heading: 'Why, and on what legal basis',
          body: [
            {
              list: [
                'To provide the service: creating your account, storing and showing your numbers, and working out overviews, returns, tax and projections. The legal basis is our agreement with you (GDPR Article 6(1)(b)).',
                'To keep the service running and secure: logs are used to fix errors, measure response times and detect and stop abuse. The legal basis is our legitimate interest in a stable and secure service (Article 6(1)(f)).',
                'To improve the service: the administrator sees a list of users with email, name, sign-in method, date of birth, sign-up and last use, and totals such as the number of users and how many have got started. Amounts are never shown there. The legal basis is legitimate interest (Article 6(1)(f)).',
                'To send the emails sign-in needs: sign-in links, email verification and password resets. We send no newsletters or marketing.',
              ],
            },
            'We do not look at your numbers. We only open your data if you ask us for help, if we need to in order to fix an error, or if the law requires it.',
          ],
        },
        {
          heading: 'Who can access it',
          body: [
            'We never sell or rent out your data. These providers process it on our behalf, as data processors:',
            {
              list: [
                'Google Cloud and Firebase (Google): run the app in Belgium, handle sign-in, send sign-in emails and keep logs.',
                'Neon: the database, located in Frankfurt, Germany.',
              ],
            },
            'If you connect an AI assistant yourself, Stonks sends the data the assistant asks for to that service. It is a data controller in its own right for what it receives, and its own privacy policy applies. You can disconnect it under Your account.',
            'We fetch prices from Yahoo Finance, exchange rates from the European Central Bank through frankfurter.dev, and the Danish positive list from skat.dk. We send them only symbols and currency codes, never anything about you.',
          ],
        },
        {
          heading: 'Transfers outside the EU',
          body: [
            'Google and Neon are US companies, and Google’s sign-in service may process data in the United States. When that happens, the transfer relies on the European Commission’s adequacy decision for the EU-U.S. Data Privacy Framework or on the Commission’s standard contractual clauses.',
          ],
        },
        {
          heading: 'How long we keep it',
          body: [
            {
              list: [
                'Your account and your numbers are kept for as long as you have an account. We do not delete inactive accounts automatically; if we start doing so, we will tell you first.',
                'If you delete your account under Your account, your data in the database and your sign-in are deleted straight away.',
                'The database’s automatic backups and a test copy we use to try out new versions may hold data from before a deletion until they are next overwritten. They are used for nothing else.',
                'Logs are deleted automatically after 30 days.',
              ],
            },
          ],
        },
        {
          heading: 'Your rights',
          body: [
            'You have the right to access the data we hold about you, to have incorrect data corrected, to have it erased, to restrict its processing, to receive your data in a common format (data portability) and to object to processing based on our legitimate interest.',
            `Most of this you can do yourself in the app: change and delete your numbers, and delete the whole account under Your account. Otherwise write to ${i.email} and we will reply within a month.`,
            'If you are unhappy with how we handle your data, you can complain to the Danish Data Protection Agency (Datatilsynet), Carl Jacobsens Vej 35, 2500 Valby, Denmark, dt@datatilsynet.dk, datatilsynet.dk.',
          ],
        },
        {
          heading: 'Cookies and browser storage',
          body: [
            'Stonks uses no cookies for statistics, advertising or tracking, and no third party sets cookies through the site. Your browser stores only what the features need:',
            {
              list: [
                'The cookie firecalc.lang remembers whether you chose Danish or English (kept for a year).',
                'The browser’s local storage remembers your choices, such as the numbers in the calculator, the currency and whether your home counts in the overview, and your email while you wait for a sign-in link.',
                'Firebase keeps your sign-in session in the browser so you stay signed in until you sign out.',
              ],
            },
          ],
        },
        {
          heading: 'Security',
          body: [
            'All traffic is encrypted with HTTPS. Your data can only be fetched when you are signed in, and each user’s data is kept apart. Access keys for connected apps are stored only in hashed form, and access to operations and the database is limited to the data controller.',
          ],
        },
        {
          heading: 'Changes',
          body: [
            'We update this policy when the app changes. The date at the top shows the latest change, and we announce larger changes in the app.',
          ],
        },
      ],
    }),

    terms: (i) => ({
      title: 'Terms of use',
      summary: [
        'Stonks is free and provided as is.',
        'The numbers are estimates, not financial advice, and prices and tax may be wrong.',
        'Your data is yours, and you can delete it at any time.',
      ],
      sections: [
        {
          heading: 'About Stonks',
          body: [
            `Stonks is a free tool for getting an overview of your own finances and working out the future. The service is run by ${i.controller}. By creating an account or signing in, you accept these terms.`,
          ],
        },
        {
          heading: 'Your account',
          body: [
            {
              list: [
                'You must be at least 18 years old.',
                'An account is for one person and their own finances.',
                'Keep your sign-in safe and tell us if you think someone else has got access.',
              ],
            },
          ],
        },
        {
          heading: 'Not financial advice',
          body: [
            'Calculations, projections, FIRE numbers, tax estimates and returns in Stonks are estimates based on your own numbers and on assumptions such as a constant return. They are not investment, tax, pension or legal advice, and future returns may turn out very differently.',
            'Do not use Stonks as the only basis for financial decisions. Your tax is assessed by the Danish Tax Agency, and for larger decisions you should talk to an adviser.',
          ],
        },
        {
          heading: 'Data from others',
          body: [
            'Prices, exchange rates and the positive list come from Yahoo Finance, the European Central Bank and skat.dk. They may be delayed, incomplete or wrong. Imports from Nordnet and Saxo may stop working when they change their files.',
            'Stonks is not affiliated with Nordnet, Saxo, Yahoo, the Danish Tax Agency or anyone else the app fetches data from or imports from.',
          ],
        },
        {
          heading: 'Your data',
          body: [
            'You own the information you put into Stonks. We use it only to provide the service, as described in the privacy policy, and you can change or delete it at any time.',
          ],
        },
        {
          heading: 'Fair use',
          body: [
            'Do not try to access other people’s data, overload or disrupt the service, get around its security, use automated tools to fetch data in bulk, or use Stonks for anything unlawful.',
            `If you find a security hole, please write to ${i.email}. We appreciate it.`,
          ],
        },
        {
          heading: 'Operation and changes',
          body: [
            'We do our best, but we do not promise that Stonks is always available or free of errors. We may change, add and remove features.',
            'If we close the service, we will give at least 30 days’ notice so you have time to save your numbers.',
          ],
        },
        {
          heading: 'Liability',
          body: [
            'Stonks is provided as is, without warranty of any kind. To the extent the law allows, we are not liable for losses, including financial losses, caused by using Stonks, calculation errors, wrong prices, lost data or downtime.',
            'This limitation does not apply where we acted intentionally or with gross negligence, and it does not restrict your rights as a consumer under Danish law.',
          ],
        },
        {
          heading: 'Ending',
          body: [
            'You can stop at any time by deleting your account under Your account. We may close an account that breaks these terms, usually after writing to you first.',
          ],
        },
        {
          heading: 'Changes to these terms',
          body: [
            'If we change the terms in a significant way, we will say so in the app before the change takes effect. If you keep using Stonks after that, the new terms apply.',
          ],
        },
        {
          heading: 'Governing law and contact',
          body: [
            'These terms are governed by Danish law, and disputes are settled by the Danish courts.',
            `Questions about the terms can be sent to ${i.email}.`,
          ],
        },
      ],
    }),
  },
};
