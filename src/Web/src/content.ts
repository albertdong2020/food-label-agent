export const home = 'https://albertdong.azurewebsites.net';
export const linkedIn = 'https://www.linkedin.com/in/albertdong/';

const canada = 'https://www.canada.ca/en/health-canada/services';
const regulations = 'https://laws-lois.justice.gc.ca/eng/regulations/C.R.C.,_c._870';

/** The saved pages that the agent searches: docs/sources/2026-12-24/manifest.csv. It uses the French versions too. */
export const sources = [
  { title: 'Food and Drug Regulations (C.R.C., c. 870), selected sections', by: 'Department of Justice Canada', url: `${regulations}/page-9.html` },
  { title: 'Nutrition Labelling: Table of Permitted Nutrient Content Statements and Claims', by: 'Health Canada', url: `${canada}/technical-documents-labelling-requirements/table-permitted-nutrient-content-statements-claims/table-document.html` },
  { title: 'Nutrition Labelling: Table of Daily Values', by: 'Health Canada', url: `${canada}/technical-documents-labelling-requirements/table-daily-values/nutrition-labelling.html` },
  { title: 'Nutrition Labelling: Table of Reference Amounts for Food', by: 'Health Canada', url: `${canada}/technical-documents-labelling-requirements/table-reference-amounts-food/nutrition-labelling.html` },
  { title: 'Front-of-package nutrition symbol labelling guide for industry', by: 'Health Canada', url: `${canada}/food-nutrition/legislation-guidelines/guidance-documents/front-package-nutrition-symbol-labelling-industry.html` },
];
