export type WorkflowInput = {
  name: string;
  required: boolean;
  description?: string | null;
};

export type MappingSource = 'none' | 'body' | 'constant';
export type ConstantType = 'string' | 'number' | 'boolean';

export type MappingRow = {
  source: MappingSource;
  path: string;
  constantType: ConstantType;
  constantValue: string;
};

export function defaultMappingRows(
  inputs: WorkflowInput[],
): Record<string, MappingRow> {
  const rows: Record<string, MappingRow> = {};
  for (const input of inputs) {
    rows[input.name] = {
      source: input.required ? 'body' : 'none',
      path: `/${input.name}`,
      constantType: 'string',
      constantValue: '',
    };
  }
  return rows;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

export function mappingRowsFromInput(
  mapping: unknown,
  inputs: WorkflowInput[],
): Record<string, MappingRow> {
  const rows = defaultMappingRows(inputs);
  const mappedInputs =
    isRecord(mapping) && isRecord(mapping.inputs) ? mapping.inputs : null;
  if (!mappedInputs) {
    return rows;
  }
  for (const input of inputs) {
    const rule = mappedInputs[input.name];
    if (!isRecord(rule) || typeof rule.from !== 'string') {
      continue;
    }
    if (rule.from === 'body' && typeof rule.path === 'string') {
      rows[input.name] = {
        source: 'body',
        path: rule.path,
        constantType: 'string',
        constantValue: '',
      };
      continue;
    }
    if (rule.from === 'constant' && 'value' in rule) {
      const value = rule.value;
      if (typeof value === 'boolean') {
        rows[input.name] = {
          source: 'constant',
          path: '',
          constantType: 'boolean',
          constantValue: value ? 'true' : 'false',
        };
      } else if (typeof value === 'number') {
        rows[input.name] = {
          source: 'constant',
          path: '',
          constantType: 'number',
          constantValue: String(value),
        };
      } else if (typeof value === 'string') {
        rows[input.name] = {
          source: 'constant',
          path: '',
          constantType: 'string',
          constantValue: value,
        };
      }
    }
  }
  return rows;
}

export function buildInputMapping(
  inputs: WorkflowInput[],
  rows: Record<string, MappingRow>,
): { inputs: Record<string, unknown> } {
  const mapped: Record<string, unknown> = {};
  for (const input of inputs) {
    const row = rows[input.name];
    if (!row || row.source === 'none') {
      if (input.required) {
        throw new Error(
          `Required workflow input '${input.name}' needs a mapping.`,
        );
      }
      continue;
    }
    if (row.source === 'body') {
      const path = row.path.trim();
      if (!path.startsWith('/')) {
        throw new Error(
          `The body path for '${input.name}' must be a JSON Pointer starting with '/'.`,
        );
      }
      mapped[input.name] = { from: 'body', path };
      continue;
    }
    if (row.constantType === 'number') {
      const text = row.constantValue.trim();
      const value = Number(text);
      if (!text || !Number.isFinite(value)) {
        throw new Error(
          `The constant for '${input.name}' must be a finite number.`,
        );
      }
      mapped[input.name] = { from: 'constant', value };
    } else if (row.constantType === 'boolean') {
      if (row.constantValue !== 'true' && row.constantValue !== 'false') {
        throw new Error(
          `The constant for '${input.name}' must be true or false.`,
        );
      }
      mapped[input.name] = {
        from: 'constant',
        value: row.constantValue === 'true',
      };
    } else {
      mapped[input.name] = {
        from: 'constant',
        value: row.constantValue,
      };
    }
  }
  return { inputs: mapped };
}
