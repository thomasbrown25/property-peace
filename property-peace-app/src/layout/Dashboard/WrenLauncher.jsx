import { useState } from 'react';
import { ButtonBase, keyframes } from '@mui/material';
import { Link } from 'react-router-dom';
import FloatingWren from 'components/FloatingWren';
import { useSubscriptionStatus } from 'hooks/useSubscription';

const bounce = keyframes({
  '0%, 48%, 100%': { translate: '0 0' },
  '22%': { translate: '0 -15px' },
  '70%': { translate: '0 -8px' }
});

const wave = keyframes({
  '0%, 100%': { transform: 'rotate(0deg)' },
  '25%': { transform: 'rotate(98deg)' },
  '43%, 78%': { transform: 'rotate(72deg)' },
  '60%': { transform: 'rotate(106deg)' }
});

export default function WrenLauncher() {
  const [pointerHovered, setPointerHovered] = useState(false);
  const { status } = useSubscriptionStatus();
  const trialExpired = status?.isTrialActive && (status.trialDaysRemaining == null || status.trialDaysRemaining <= 0);

  return (
    <ButtonBase
      component={Link}
      to="/landlord/ai-center?new=1"
      aria-label="Wren AI"
      disabled={trialExpired}
      disableRipple
      data-wren-hovered={pointerHovered || undefined}
      onPointerEnter={(event) => {
        if (event.pointerType !== 'touch') setPointerHovered(true);
      }}
      onPointerLeave={() => setPointerHovered(false)}
      onPointerCancel={() => setPointerHovered(false)}
      sx={(theme) => ({
        position: 'fixed',
        right: 'calc(16px + env(safe-area-inset-right, 0px))',
        bottom: 'calc(28px + env(safe-area-inset-bottom, 0px))',
        zIndex: theme.zIndex.appBar - 1,
        width: { xs: 56, sm: 64 },
        height: { xs: 56, sm: 64 },
        borderRadius: '50%',
        '&.Mui-disabled': { opacity: 0.45 },
        '&:focus-visible': { outline: `2px solid ${theme.palette.primary.main}`, outlineOffset: 2 },
        '@media (prefers-reduced-motion: no-preference)': {
          '&:not(.Mui-disabled):is([data-wren-hovered], :focus-visible)': {
            '& [data-wren-figure]': { animation: `${bounce} 520ms ease-in-out` },
            '& [data-wren-wing]': { animation: `${wave} 740ms ease-in-out 520ms both` }
          }
        }
      })}
    >
      <FloatingWren placement="launcher" />
    </ButtonBase>
  );
}
