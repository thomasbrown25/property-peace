import { alpha } from '@mui/material/styles';

// Match the lease payment-history deal, directed downward for dashboard lists.
export const dashboardSlideDownSx = {
  '@keyframes dashboardSlideDown': {
    from: { opacity: 0, transform: 'translateY(-28px) scale(0.98)' },
    to: { opacity: 1, transform: 'translateY(0) scale(1)' }
  },
  animation: 'dashboardSlideDown 420ms cubic-bezier(0.22, 1, 0.36, 1) both',
  animationDelay: 'var(--dashboard-deal-delay, 0ms)',
  transformOrigin: 'top center',
  '@media (prefers-reduced-motion: reduce)': { animation: 'none' }
};

export const dashboardEntranceDelay = (index) => `${Math.min(index * 75, 450)}ms`;

export const dashboardRowHoverColor = 'action.hover';

export const dashboardRowHoverSx = {
  '@media (hover: hover)': {
    '&:hover': { bgcolor: dashboardRowHoverColor }
  },
  '@media (hover: hover) and (prefers-reduced-motion: no-preference)': {
    transition: 'background-color 180ms ease-out',
    '& > *': { transition: 'translate 180ms ease-out' },
    '&:hover > *': { translate: '0 -2px' }
  }
};

export const dashboardRowLinkSx = {
  color: 'inherit',
  textDecoration: 'none',
  '&:focus-visible': {
    outline: '2px solid',
    outlineColor: 'primary.main',
    outlineOffset: -2
  }
};

export const dashboardRaisedRowSx = {
  position: 'relative',
  '&:hover': { zIndex: 1 }
};

export const dashboardSidebarItemSx = {
  ...dashboardRaisedRowSx,
  bgcolor: 'background.paper',
  border: '1px solid',
  borderBottomWidth: 0,
  borderColor: 'divider',
  '&:first-child': { borderTopLeftRadius: '2px', borderTopRightRadius: '2px' },
  '&:last-child': { borderBottomWidth: 1, borderBottomLeftRadius: '2px', borderBottomRightRadius: '2px' }
};

export const dashboardRowLiftSx = {
  position: 'relative',
  isolation: 'isolate',
  // Lift the painted surface and its contents while the clickable area stays in place.
  '&::before': {
    content: '""',
    position: 'absolute',
    inset: 0,
    zIndex: -1,
    bgcolor: 'background.paper',
    borderRadius: 'inherit',
    pointerEvents: 'none'
  },
  '&:hover::before': {
    boxShadow: (theme) => {
      const green = theme.palette.success.main;
      return `0 0 0 1px ${alpha(green, 0.72)}, 0 0 14px 2px ${alpha(green, 0.38)}`;
    }
  },
  '@media (prefers-reduced-motion: no-preference)': {
    '&::before': { transition: 'translate 160ms ease-out, box-shadow 160ms ease-out' },
    '& > *': { transition: 'translate 160ms ease-out' },
    '&:hover::before, &:hover > *': { translate: '0 -3px' }
  }
};

export const dashboardSidebarRowSx = {
  ...dashboardRowLinkSx,
  ...dashboardRowLiftSx,
  display: 'flex',
  alignItems: 'center',
  gap: 1.25,
  py: 1,
  px: 1.5,
  borderRadius: 'inherit'
};
