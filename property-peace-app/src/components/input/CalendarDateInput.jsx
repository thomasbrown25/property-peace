import { useId, useState } from 'react';
import { IconButton, InputAdornment, Popover, TextField } from '@mui/material';
import { CalendarOutlined } from '@ant-design/icons';
import { DateCalendar, LocalizationProvider } from '@mui/x-date-pickers';
import { AdapterDateFns } from '@mui/x-date-pickers/AdapterDateFns';
import { calendarDate } from 'utils/successorLease.mjs';

export default function CalendarDateInput({ label, value, onChange, required }) {
  const calendarId = useId();
  const [anchor, setAnchor] = useState(null);
  const date = calendarDate(value);
  const closeCalendar = () => setAnchor(null);

  return (
    <>
      <TextField
        fullWidth
        required={required}
        label={label}
        value={value}
        placeholder="YYYY-MM-DD"
        helperText="YYYY-MM-DD"
        onChange={(event) => onChange(event.target.value)}
        slotProps={{
          inputLabel: { shrink: true },
          htmlInput: { maxLength: 10 },
          input: {
            endAdornment: (
              <InputAdornment position="end">
                <IconButton
                  aria-label={`Choose ${label.toLowerCase()} from calendar`}
                  aria-haspopup="dialog"
                  aria-expanded={Boolean(anchor)}
                  aria-controls={anchor ? calendarId : undefined}
                  edge="end"
                  onClick={(event) => setAnchor(event.currentTarget)}
                >
                  <CalendarOutlined />
                </IconButton>
              </InputAdornment>
            )
          }
        }}
      />
      <Popover
        open={Boolean(anchor)}
        anchorEl={anchor}
        onClose={closeCalendar}
        anchorOrigin={{ vertical: 'bottom', horizontal: 'right' }}
        transformOrigin={{ vertical: 'top', horizontal: 'right' }}
        slotProps={{ paper: { id: calendarId, role: 'dialog', 'aria-label': `${label} calendar` } }}
      >
        <LocalizationProvider dateAdapter={AdapterDateFns}>
          <DateCalendar
            value={date ? new Date(`${date}T00:00:00`) : null}
            onChange={(next, selectionState) => {
              if (selectionState !== 'finish') return;
              onChange(calendarDate(next) ?? '');
              closeCalendar();
            }}
          />
        </LocalizationProvider>
      </Popover>
    </>
  );
}
