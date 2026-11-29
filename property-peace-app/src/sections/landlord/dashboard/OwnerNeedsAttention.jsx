import { Box, Link, Stack, Typography } from '@mui/material';
import { Link as RouterLink } from 'react-router-dom';
import AppIcon from 'components/AppIcon';
import { dashboardRowHoverSx, dashboardRowLinkSx, dashboardSlideDownSx } from './dashboardEntrance.mjs';

export default function OwnerNeedsAttention({ items, loading, error }) {
  const status = error ? 'Some items could not be loaded.' : loading ? 'Checking for items…' : 'All caught up.';

  return (
    <Box component="section" aria-labelledby="owner-needs-attention-heading">
      <Typography id="owner-needs-attention-heading" component="h2" variant="h5" fontWeight={700} sx={{ mb: 1.5 }}>
        Needs attention
      </Typography>
      {items.length > 0 && (
        <Box
          component="ul"
          sx={{ ...dashboardSlideDownSx, m: 0, p: 0, listStyle: 'none', border: '1px solid', borderColor: 'divider', borderRadius: 2 }}
        >
          {items.map(({ key, label, detail, href }) => (
            <Box component="li" key={key} sx={{ '& + &': { borderTop: '1px solid', borderColor: 'divider' } }}>
              <Link
                component={RouterLink}
                to={href}
                underline="none"
                sx={{ ...dashboardRowLinkSx, ...dashboardRowHoverSx, display: 'flex', alignItems: 'center', gap: 1.25, px: 1.5, py: 1.25 }}
              >
                <Stack sx={{ flex: 1, minWidth: 0, overflowWrap: 'anywhere' }}>
                  <Typography variant="body2" fontWeight={600}>{label}</Typography>
                  {detail && <Typography variant="caption" color="text.secondary">{detail}</Typography>}
                </Stack>
                <AppIcon name="arrowRight" />
              </Link>
            </Box>
          ))}
        </Box>
      )}
      {(items.length === 0 || error) && (
        <Typography role="status" color="text.secondary" variant="body2" sx={{ mt: items.length ? 1 : 0 }}>
          {status}
        </Typography>
      )}
    </Box>
  );
}
