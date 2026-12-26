import { render, screen, within } from '@testing-library/react';
import { HowItWorks } from './HowItWorks';

beforeEach(() => { render(<HowItWorks />); });

it('has a target for every link inside the page', () => {
  const links = [...document.querySelectorAll<HTMLAnchorElement>('a[href^="#"]')].map((a) => a.getAttribute('href')!.slice(1));
  expect(links.length).toBeGreaterThan(5);
  expect(links.filter((id) => !document.getElementById(id))).toEqual([]);
});

it('says which final tests missed their target, not only with colour', () => {
  const table = within(screen.getByRole('table', { name: 'Final tests' }));
  expect(table.getAllByText('Missed')).toHaveLength(4);
  expect(table.getAllByText('Met')).toHaveLength(4);
});
