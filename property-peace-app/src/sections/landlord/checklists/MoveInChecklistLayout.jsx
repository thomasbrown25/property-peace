import { ArrowLeftOutlined } from '@ant-design/icons';
import BorderOutlined from '@ant-design/icons/BorderOutlined';
import CheckSquareFilled from '@ant-design/icons/CheckSquareFilled';
import { alpha, Box, Button, ButtonBase, LinearProgress, Stack, Typography } from '@mui/material';
import PropTypes from 'prop-types';
import { Link } from 'react-router-dom';
import moveInIllustration from 'assets/images/app-icons/checklist-move-in.webp';
import { dashboardSidebarItemSx, dashboardSidebarRowSx } from '../dashboard/dashboardEntrance.mjs';

const taskRowSx = {
  ...dashboardSidebarRowSx,
  display: 'grid',
  gridTemplateColumns: { xs: '32px minmax(0, 1fr)', sm: '36px minmax(0, 1fr) auto' },
  columnGap: { xs: 1, sm: 1.5 },
  rowGap: 0.75,
  alignItems: 'start',
  px: { xs: 1.5, sm: 2 }
};

const taskIndicatorSx = { display: 'grid', placeItems: 'center', height: 26 };

export function MoveInChecklistHeader({ backPath, property, rentalDetails, progress }) {
  return (
    <Stack spacing={2}>
      <Button
        component={Link}
        to={backPath}
        startIcon={<ArrowLeftOutlined />}
        size="small"
        sx={{ alignSelf: 'flex-start', color: 'text.secondary', px: 0.75, ml: -0.75, textTransform: 'none' }}
      >
        Checklists
      </Button>
      <Stack direction="row" alignItems="center" spacing={{ xs: 1.5, sm: 2 }}>
        <Box
          sx={(theme) => ({
            p: 0.75, borderRadius: 2.5, flexShrink: 0, bgcolor: alpha(theme.palette.primary.main, 0.08)
          })}
        >
          <Box component="img" src={moveInIllustration} alt="" sx={{ display: 'block', width: { xs: 48, sm: 60 }, height: 'auto' }} />
        </Box>
        <Box sx={{ minWidth: 0, overflowWrap: 'anywhere' }}>
          <Typography variant="h3" component="h1" fontWeight={700}>Move-in checklist</Typography>
          <Typography variant="body1" fontWeight={600} sx={{ mt: 0.5 }}>{property}</Typography>
          {rentalDetails && <Typography variant="body2" color="text.secondary">{rentalDetails}</Typography>}
        </Box>
      </Stack>
      <Stack direction="row" spacing={1.5} alignItems="center" sx={{ width: '100%', maxWidth: 360 }}>
        <Typography variant="body2" fontWeight={600} sx={{ flexShrink: 0 }}>{progress.done} of {progress.total} complete</Typography>
        <LinearProgress
          variant="determinate"
          value={progress.percent}
          aria-label="Checklist progress"
          sx={(theme) => ({
            flex: 1,
            height: 6,
            borderRadius: 999,
            bgcolor: alpha(theme.palette.success.main, 0.14),
            '& .MuiLinearProgress-bar': { bgcolor: theme.palette.success.main, borderRadius: 999 }
          })}
        />
      </Stack>
    </Stack>
  );
}

MoveInChecklistHeader.propTypes = {
  backPath: PropTypes.string.isRequired,
  property: PropTypes.string.isRequired,
  rentalDetails: PropTypes.string,
  progress: PropTypes.shape({ done: PropTypes.number, total: PropTypes.number, percent: PropTypes.number }).isRequired
};

export function MoveInTaskSquare({ status }) {
  const complete = status === 'done';
  return (
    <Box
      component="span"
      aria-hidden="true"
      sx={{ display: 'inline-flex', fontSize: '1.15rem', color: complete ? 'primary.main' : 'secondary.300' }}
    >
      {complete ? <CheckSquareFilled /> : <BorderOutlined />}
    </Box>
  );
}

MoveInTaskSquare.propTypes = { status: PropTypes.string.isRequired };

export function MoveInReportTaskRow({ status, percent, reportTitle, to, state, onStart, busy }) {
  const activationProps = to ? { component: Link, to, state } : { onClick: onStart, disabled: busy };
  return (
    <Box component="li" sx={dashboardSidebarItemSx}>
      <ButtonBase
        {...activationProps}
        aria-label={`Complete condition report, ${percent}% complete`}
        sx={{
          ...taskRowSx,
          gridTemplateColumns: { xs: '32px minmax(0, 1fr)', sm: '36px minmax(0, 1fr)' },
          width: '100%',
          textAlign: 'left',
          color: 'text.primary',
          '&.Mui-focusVisible': { outline: '2px solid', outlineColor: 'primary.main', outlineOffset: -2 }
        }}
      >
        <Box component="span" sx={taskIndicatorSx}>
          <MoveInTaskSquare status={status} />
        </Box>
        <Box component="span" sx={{ minWidth: 0, overflowWrap: 'anywhere' }}>
          <Box component="span" sx={{ display: 'flex', flexWrap: 'wrap', alignItems: 'baseline', columnGap: 1 }}>
            <Typography component="span" variant="body1" fontWeight={650}>Complete condition report</Typography>
            <Typography component="span" variant="body2" fontWeight={400} color="text.secondary" sx={{ whiteSpace: 'nowrap' }}>
              {percent}% complete
            </Typography>
          </Box>
          <Typography component="span" variant="body2" color="text.secondary" display="block" sx={{ mt: 0.25 }}>
            {reportTitle || 'Document the condition of the rental at move-in.'}
          </Typography>
        </Box>
      </ButtonBase>
    </Box>
  );
}

MoveInReportTaskRow.propTypes = {
  status: PropTypes.string.isRequired,
  percent: PropTypes.number.isRequired,
  reportTitle: PropTypes.string,
  to: PropTypes.string,
  state: PropTypes.object,
  onStart: PropTypes.func.isRequired,
  busy: PropTypes.bool
};

export function MoveInTaskRow({ id, title, controlId, indicator, children, actions, onActivate, disabled }) {
  return (
    <Box component="li" sx={dashboardSidebarItemSx}>
      <Box
        sx={{ ...taskRowSx, cursor: disabled ? undefined : 'pointer' }}
        onClick={(event) => {
          if (!disabled && !event.target.closest('button, input, label, a, .MuiCheckbox-root')) onActivate();
        }}
      >
        <Box sx={taskIndicatorSx}>{indicator}</Box>
        <Box sx={{ minWidth: 0, overflowWrap: 'anywhere' }}>
          <Typography id={id} component="h2" variant="body1" fontWeight={650}>
            {controlId ? <Box component="label" htmlFor={controlId} sx={{ cursor: 'pointer' }}>{title}</Box> : title}
          </Typography>
          {children && <Box sx={{ mt: 0.25 }}>{children}</Box>}
        </Box>
        {actions && (
          <Stack
            direction="row"
            spacing={0.5}
            useFlexGap
            flexWrap="wrap"
            sx={{ gridColumn: { xs: '2', sm: '3' }, alignSelf: 'center', justifyContent: { sm: 'flex-end' } }}
          >
            {actions}
          </Stack>
        )}
      </Box>
    </Box>
  );
}

MoveInTaskRow.propTypes = {
  id: PropTypes.string,
  title: PropTypes.string.isRequired,
  controlId: PropTypes.string,
  indicator: PropTypes.node.isRequired,
  children: PropTypes.node,
  actions: PropTypes.node,
  onActivate: PropTypes.func.isRequired,
  disabled: PropTypes.bool
};
