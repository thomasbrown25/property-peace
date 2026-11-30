import PropTypes from 'prop-types';
import { alpha, Box, keyframes } from '@mui/material';
import wrenMascot from 'assets/images/logos/wren-floating-forest.webp';
import wrenShoulderFill from 'assets/images/logos/wren-shoulder-fill.webp';
import { brand } from 'themes/brand';

const hover = keyframes({
  '0%, 100%': { transform: 'translateY(0)' },
  '50%': { transform: 'translateY(calc(0px - var(--wren-rise)))' }
});

const pulse = keyframes({
  '0%, 100%': { transform: 'scale(1.06)', opacity: 1 },
  '50%': { transform: 'scale(0.88)', opacity: 0.64 }
});

// The fill sits behind the original torso and only shows where the front wing lifts away.
const shoulderFillMask =
  'polygon(0 62%, 24% 61%, 29% 57%, 39% 53.5%, 53% 53.5%, 57% 57%, 57% 68%, 54% 74%, 49% 80%, 42% 86%, 34% 91%, 0 91%)';
const bodyMask =
  'polygon(0 0, 100% 0, 100% 100%, 0 100%, 0 89%, 33% 89%, 41% 84%, 47% 79%, 52% 73%, 55% 67%, 55% 58%, 52% 55%, 46% 57.5%, 40% 55%, 36% 56%, 29% 59%, 25% 63%, 0 64%)';
const wingMask =
  'polygon(40% 55%, 46% 55%, 50% 54.5%, 52% 57%, 53.5% 62%, 53% 68%, 51% 73%, 47% 79%, 41% 84%, 35% 87%, 30% 88%, 25% 87%, 22% 84%, 20% 81%, 21% 79%, 19.5% 77.5%, 18% 74%, 19% 70.5%, 21% 68%, 21% 66%, 26% 61%, 33% 57%)';
const spriteLayerSx = { position: 'absolute', inset: 0, width: '100%', height: '100%' };

const cycle = '4s ease-in-out infinite';
const sizes = {
  launcher: { width: { xs: 58, sm: 88 }, height: { xs: 70, sm: 104 }, ringWidth: { xs: 32, sm: 48 } },
  sidebar: { width: 34, height: 44, ringWidth: 20 },
  welcome: { width: { xs: 72, sm: 96 }, height: { xs: 106, sm: 144 }, ringWidth: '60%' },
  reply: { width: 40, height: 46, ringWidth: 20, rise: '6px' }
};

export default function FloatingWren({ placement, launcherSize }) {
  const compact = placement !== 'welcome' && !launcherSize;
  const launcher = placement === 'launcher';
  const { ringWidth, rise = compact ? '2px' : '7px', ...stageSize } = launcherSize
    ? { ...launcherSize, ringWidth: '60%' }
    : sizes[placement];

  return (
    <Box
      aria-hidden="true"
      data-wren-stage
      sx={{
        '--wren-rise': rise,
        display: 'grid',
        gridTemplateRows: `minmax(0, 1fr) ${compact ? '4px' : '9px'}`,
        justifyItems: 'center',
        rowGap: compact ? '2px' : '4px',
        flexShrink: 0,
        boxSizing: 'border-box',
        ...stageSize,
        mt: placement === 'welcome' ? 2 : 0,
        pt: 'var(--wren-rise)',
        '@media (prefers-reduced-motion: reduce)': {
          '&&, && *': { animation: 'none !important' }
        }
      }}
    >
      <Box
        data-wren-figure="true"
        sx={{
          position: 'relative',
          width: launcher ? 'auto' : '100%',
          height: '100%',
          minHeight: 0,
          ...(launcher && { aspectRatio: '308 / 432', pointerEvents: 'none' }),
          animation: `${hover} ${cycle}`
        }}
      >
        {launcher && <Box component="img" src={wrenShoulderFill} alt="" sx={{ ...spriteLayerSx, clipPath: shoulderFillMask }} />}
        <Box
          component="img"
          src={wrenMascot}
          alt=""
          sx={{
            display: 'block',
            width: '100%',
            height: '100%',
            minHeight: 0,
            objectFit: 'contain',
            objectPosition: 'center bottom',
            ...(launcher && { position: 'relative', clipPath: bodyMask })
          }}
        />
        {launcher && (
          <Box
            component="img"
            src={wrenMascot}
            alt=""
            data-wren-wing="true"
            sx={{ ...spriteLayerSx, clipPath: wingMask, transformOrigin: '46% 54%' }}
          />
        )}
      </Box>
      <Box
        sx={(theme) => {
          const darkSurface = theme.palette.mode === 'dark';
          return {
            width: ringWidth,
            height: '100%',
            boxSizing: 'border-box',
            ml: compact ? 0.5 : 1.5,
            border: '1px solid',
            borderColor: darkSurface ? brand.teal : alpha(brand.forest, 0.65),
            borderRadius: '50%',
            background: `radial-gradient(ellipse, ${alpha(brand.forest, 0.15)} 25%, ${alpha(brand.teal, 0.5)} 100%)`,
            boxShadow: `0 0 ${compact ? '4px' : '10px'} ${alpha(brand.teal, darkSurface ? 0.58 : 0.32)}`,
            opacity: 0.84,
            animation: `${pulse} ${cycle}`
          };
        }}
      />
    </Box>
  );
}

FloatingWren.propTypes = {
  placement: PropTypes.oneOf(['launcher', 'sidebar', 'welcome', 'reply']).isRequired,
  launcherSize: PropTypes.shape({ width: PropTypes.number.isRequired, height: PropTypes.number.isRequired })
};
