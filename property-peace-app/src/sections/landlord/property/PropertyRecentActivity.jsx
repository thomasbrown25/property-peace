import { useId } from 'react';
import { Link as RouterLink } from 'react-router-dom';
import { Box, Link, Stack, Typography } from '@mui/material';
import { ArrowRightOutlined, RightOutlined } from '@ant-design/icons';
import MainCard from 'components/MainCard';
import { formatCurrency } from 'utils/formatters';

function RecentActivityRow({ item, icon, children }) {
  const isMoney = item.type === 'money';

  return (
    <Box
      component="details"
      sx={{
        '&[open] > summary': { bgcolor: 'action.hover' },
        '&[open] > summary .recent-activity-chevron': { transform: 'rotate(90deg)' }
      }}
    >
      <Box
        component="summary"
        sx={{
          alignItems: 'center',
          borderRadius: 0.75,
          columnGap: { xs: 0.75, sm: 1 },
          cursor: 'pointer',
          display: 'grid',
          gridTemplateColumns: '18px minmax(0, 1fr) auto 14px',
          listStyle: 'none',
          minHeight: 44,
          px: 0.75,
          py: 0.75,
          '&::-webkit-details-marker': { display: 'none' },
          '&:hover': { bgcolor: 'action.hover' },
          '&:focus-visible': { outline: '2px solid', outlineColor: 'primary.main', outlineOffset: -2 }
        }}
      >
        <Box
          component="span"
          aria-hidden="true"
          sx={{
            display: 'inline-flex',
            justifyContent: 'center',
            color: isMoney
              ? (theme) => theme.palette.mode === 'dark' ? theme.palette.brand.mint : theme.palette.brand.teal
              : 'text.secondary'
          }}
        >
          {icon}
        </Box>
        <Typography component="span" variant="body2" fontWeight={650} sx={{ minWidth: 0, overflowWrap: 'anywhere' }}>
          {item.title}
        </Typography>
        {isMoney && Number.isFinite(item.amount) && (
          <Typography
            component="span"
            variant="body2"
            fontWeight={700}
            sx={{
              color: (theme) => theme.palette.mode === 'dark' ? theme.palette.brand.mint : theme.palette.brand.teal,
              fontVariantNumeric: 'tabular-nums',
              gridColumn: 3,
              whiteSpace: 'nowrap'
            }}
          >
            {item.amount > 0 ? '+' : ''}{formatCurrency(item.amount)}
          </Typography>
        )}
        <Box
          component="span"
          aria-hidden="true"
          className="recent-activity-chevron"
          sx={{ color: 'text.secondary', display: 'inline-flex', fontSize: 12, gridColumn: 4, justifyContent: 'center' }}
        >
          <RightOutlined />
        </Box>
      </Box>
      <Box sx={{ pl: { xs: 3.75, sm: 4 }, pr: 0.75, pt: 0.75, pb: 1.25, overflowWrap: 'anywhere' }}>
        {children}
      </Box>
    </Box>
  );
}

export default function PropertyRecentActivity({ groups, propertyId, getIcon, renderDetails }) {
  const headingId = useId();

  return (
    <MainCard
      component="section"
      aria-labelledby={headingId}
      border={false}
      content={false}
      sx={{ p: { xs: 1.5, sm: 2 }, border: 'none', '&:hover': { boxShadow: 'none' } }}
    >
      <Stack direction="row" alignItems="center" justifyContent="space-between" gap={1} flexWrap="wrap" sx={{ mb: 1 }}>
        <Typography id={headingId} component="h2" variant="h5" fontWeight={700}>
          Recent activity
        </Typography>
        <Link
          component={RouterLink}
          to={`/landlord/property-activity/${propertyId}`}
          variant="body2"
          underline="hover"
          sx={{ display: 'inline-flex', alignItems: 'center', gap: 0.75, fontWeight: 600, py: 0.25 }}
        >
          View all activity
          <ArrowRightOutlined aria-hidden="true" />
        </Link>
      </Stack>

      {groups.length === 0 ? (
        <Typography variant="body2" color="text.secondary" sx={{ py: 1.5 }}>
          No activity for this property yet.
        </Typography>
      ) : (
        <Box component="ol" role="list" sx={{ listStyle: 'none', m: 0, p: 0 }}>
          {groups.map(({ key, label, items }) => (
            <Box
              component="li"
              key={key}
              sx={{
                borderTop: '1px solid',
                borderColor: 'divider',
                display: 'grid',
                gridTemplateColumns: { xs: 'minmax(0, 1fr)', sm: '88px minmax(0, 1fr)' },
                columnGap: 1.25
              }}
            >
              <Typography
                component="time"
                dateTime={key}
                variant="caption"
                color="text.secondary"
                fontWeight={600}
                sx={{ pt: { xs: 0.75, sm: 1.1 } }}
              >
                {label}
              </Typography>
              <Box component="ul" role="list" sx={{ listStyle: 'none', m: 0, p: 0, minWidth: 0 }}>
                {items.map((item) => (
                  <Box component="li" key={item.id} sx={{ '& + li': { borderTop: '1px solid', borderColor: 'divider' } }}>
                    <RecentActivityRow item={item} icon={getIcon(item.type)}>
                      {renderDetails(item)}
                    </RecentActivityRow>
                  </Box>
                ))}
              </Box>
            </Box>
          ))}
        </Box>
      )}
    </MainCard>
  );
}
