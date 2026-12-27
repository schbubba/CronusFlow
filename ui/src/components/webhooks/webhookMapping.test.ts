import { describe, expect, it } from 'vitest';
import {
  buildInputMapping,
  defaultMappingRows,
  mappingRowsFromInput,
} from './webhookMapping';

const inputs = [
  { name: 'customerId', required: true },
  { name: 'note', required: false },
];

describe('webhookMapping', () => {
  it('parses body and scalar constant mappings into editable rows', () => {
    const rows = mappingRowsFromInput(
      {
        inputs: {
          customerId: { from: 'body', path: '/customer/id' },
          note: { from: 'constant', value: 7 },
        },
      },
      inputs,
    );

    expect(rows.customerId).toMatchObject({
      source: 'body',
      path: '/customer/id',
    });
    expect(rows.note).toMatchObject({
      source: 'constant',
      constantType: 'number',
      constantValue: '7',
    });
  });

  it('builds the closed mapping object and rejects missing required values', () => {
    const rows = defaultMappingRows(inputs);
    rows.note = {
      source: 'constant',
      path: '',
      constantType: 'boolean',
      constantValue: 'true',
    };

    expect(buildInputMapping(inputs, rows)).toEqual({
      inputs: {
        customerId: { from: 'body', path: '/customerId' },
        note: { from: 'constant', value: true },
      },
    });

    expect(() =>
      buildInputMapping(inputs, {
        ...rows,
        customerId: { ...rows.customerId, source: 'none' },
      }),
    ).toThrow("Required workflow input 'customerId' needs a mapping.");
    expect(() =>
      buildInputMapping(inputs, {
        ...rows,
        customerId: { ...rows.customerId, path: 'customerId' },
      }),
    ).toThrow("must be a JSON Pointer starting with '/'");
    expect(() =>
      buildInputMapping(inputs, {
        ...rows,
        note: {
          source: 'constant',
          path: '',
          constantType: 'number',
          constantValue: 'not-a-number',
        },
      }),
    ).toThrow('must be a finite number');
  });
});
