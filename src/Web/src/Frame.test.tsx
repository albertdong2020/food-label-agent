import { act, fireEvent, render, screen } from '@testing-library/react';
import { Header } from './Frame';

it('hides the top menu on the way down and shows it on the way up', () => {
  Object.defineProperty(document.documentElement, 'scrollHeight', { value: 5000, configurable: true });
  render(<Header />);
  const menu = screen.getByRole('banner');
  const away = () => menu.classList.contains('away');
  const scrollTo = (y: number) => act(() => { window.scrollY = y; fireEvent.scroll(window); });

  scrollTo(600);
  expect(away()).toBe(true);
  scrollTo(597);
  expect(away()).toBe(true);
  scrollTo(570);
  expect(away()).toBe(false);
  scrollTo(900);
  expect(away()).toBe(true);
  fireEvent.focus(screen.getByRole('link', { name: 'Products' }));
  expect(away()).toBe(false);
});
