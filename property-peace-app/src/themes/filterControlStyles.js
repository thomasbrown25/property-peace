export const filterControlSx = {
  bgcolor: 'background.paper',
  borderRadius: 1.75,
  '&.Mui-focused .MuiOutlinedInput-notchedOutline': { borderColor: 'primary.main' }
};

export function getFilterToolbarGridSx(filterWidths) {
  const filterColumns = filterWidths.map((width) => `minmax(${width}px, max-content)`).join(' ');

  return {
    display: 'grid',
    gridTemplateColumns: {
      xs: 'repeat(2, minmax(0, 1fr))',
      md: `minmax(0, 1fr) ${filterColumns}`
    },
    gap: 1.1,
    alignItems: 'center',
    '& > *': { minWidth: 0 }
  };
}

export const filterToolbarSearchSx = {
  gridColumn: { xs: '1 / -1', md: 'auto' },
  minWidth: 0
};

export const leaseSelectorLabelSx = {
  color: 'text.secondary',
  fontWeight: 700,
  lineHeight: 1,
  letterSpacing: 0.35
};
