import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { transformSync } from 'esbuild';
import { calendarDate } from '../../utils/successorLease.mjs';

const source = readFileSync(new URL('./CalendarDateInput.jsx', import.meta.url), 'utf8');
const { code } = transformSync(source
  .replace(/^import .*;\r?\n/gm, '')
  .replace('export default function', 'function'), { loader: 'jsx' });

test('the lease date field accepts partial typing and picks the same date format from the calendar', () => {
  const changes = [];
  let anchor = null;
  const element = (type, props, ...children) => ({ type, props, children });
  const components = ['TextField', 'InputAdornment', 'IconButton', 'CalendarOutlined', 'Popover', 'LocalizationProvider', 'DateCalendar', 'AdapterDateFns'];
  const create = new Function('React', 'useId', 'useState', 'calendarDate', ...components, `${code}\nreturn CalendarDateInput;`);
  const DateInput = create(
    { Fragment: 'fragment', createElement: element }, () => 'calendar', () => [anchor, (value) => { anchor = value; }],
    calendarDate, ...components
  );
  const render = (value) => DateInput({ label: 'Lease start date', value, onChange: (date) => changes.push(date), required: true });
  const [field, popover] = render('').children;
  assert.ok(!field.props.type || field.props.type === 'text');
  field.props.onChange({ target: { value: '2027-02-' } });
  const [editedField] = render(changes[0]).children;
  assert.equal(editedField.props.value, '2027-02-');

  const button = field.props.slotProps.input.endAdornment.children[0];
  assert.equal(popover.props.open, false);
  button.props.onClick({ currentTarget: {} });
  const [, openCalendar] = render('2027-02-18').children;
  assert.equal(openCalendar.props.open, true);
  const calendar = openCalendar.children[0].children[0];
  assert.equal(calendar.props.value.getDate(), 18);
  calendar.props.onChange(new Date(2027, 1, 28), 'finish');

  assert.deepEqual(changes, ['2027-02-', '2027-02-28']);
  assert.equal(anchor, null);
});
