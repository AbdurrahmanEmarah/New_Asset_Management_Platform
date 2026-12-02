import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../shared/api/http';
import { createDemoSearchApi } from './api/demoSearch';
import { renderWorkspace } from './test-utils';

const box = () => screen.findByRole('combobox', { name: 'Search assets, work orders and parts' });

describe('Global search', () => {
  it('groups results by type with subtitle and site, and waits for 2 characters', async () => {
    const { search } = renderWorkspace('/dashboard');
    const input = await box();
    await userEvent.type(input, 'c');
    await new Promise((r) => setTimeout(r, 300));
    expect(search.search).not.toHaveBeenCalled();
    await userEvent.type(input, 'hiller');
    const list = await screen.findByRole('listbox', { name: 'Search results' });
    const assets = await within(list).findByRole('group', { name: 'Assets' });
    expect(within(assets).getAllByRole('option')).toHaveLength(2);
    expect(within(assets).getAllByText('HVAC unit · Plant room level 2 · Tower B')).toHaveLength(2);
    expect(within(list).getByRole('group', { name: 'Work orders' })).toHaveTextContent('WO-000003 Quarterly chiller service');
    expect(search.search).toHaveBeenLastCalledWith('chiller', 20);
  });

  it('opens with "/" and Ctrl+K, moves with the arrow keys and opens a result with Enter', async () => {
    renderWorkspace('/dashboard');
    const input = await box();
    fireEvent.keyDown(document.body, { key: '/' });
    expect(input).toHaveFocus();
    input.blur();
    fireEvent.keyDown(document.body, { key: 'k', ctrlKey: true });
    expect(input).toHaveFocus();
    await userEvent.type(input, 'wo-00000');
    const list = await screen.findByRole('listbox');
    await waitFor(() => expect(within(list).getAllByRole('option').length).toBeGreaterThan(1));
    expect(within(list).getAllByRole('option')[0]).toHaveAttribute('aria-selected', 'true');
    await userEvent.keyboard('{ArrowDown}');
    const second = within(list).getAllByRole('option')[1]!;
    expect(second).toHaveAttribute('aria-selected', 'true');
    expect(input).toHaveAttribute('aria-activedescendant', second.id);
    await userEvent.keyboard('{Enter}');
    expect(await screen.findByRole('heading', { name: /Condenser fan 2 vibration high/ })).toBeInTheDocument();
  });

  it('says when nothing matches, and while the index is still being built', async () => {
    renderWorkspace('/dashboard', { assets: { indexing: true } });
    await userEvent.type(await box(), 'zzz');
    expect(await screen.findByText("Nothing matches 'zzz'.")).toBeInTheDocument();
    expect(screen.getByText('Building the search index for your company… results may be incomplete.')).toBeInTheDocument();
  });

  it('shows an error with Try again', async () => {
    const demo = createDemoSearchApi();
    let down = true;
    const search = vi.fn(async (q: string, limit?: number) => {
      if (down) throw new ApiError(503, 'Search is down.');
      return demo.search(q, limit);
    });
    renderWorkspace('/dashboard', { assets: { search: { search } } });
    await userEvent.type(await box(), 'belt');
    expect(await screen.findByText(/Search didn't work: Search is down./)).toBeInTheDocument();
    down = false;
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('option', { name: /BLT-A42 V-belt A42/ })).toBeInTheDocument();
  });

  it('leaves "/" alone while typing in a field', async () => {
    renderWorkspace('/assets');
    const field = await screen.findByLabelText('Search by tag or name');
    await userEvent.type(field, 'a/b');
    expect(field).toHaveValue('a/b');
    expect(await box()).not.toHaveFocus();
  });
});
