import PropTypes from 'prop-types';
import { useEffect, useRef } from 'react';
import { Box } from '@mui/material';
import { Stack } from '@mui/material';
import { Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import AuthWrapper from 'sections/auth/AuthWrapper';

export default function PasswordRecoveryLayout({ title, description, focusTitle = false, children }) {
  const headingRef = useRef(null);

  useEffect(() => {
    if (focusTitle) headingRef.current?.focus();
  }, [focusTitle, title]);

  return (
    <AuthWrapper focused>
      <Stack spacing={3} sx={{ width: '100%', maxWidth: 440, mx: 'auto' }}>
        <Box>
          <Box
            aria-hidden="true"
            sx={(theme) => ({
              position: 'relative',
              width: 56,
              height: 56,
              mx: 'auto',
              mb: 2.5,
              borderRadius: '16px',
              bgcolor: alpha(theme.palette.primary.main, 0.12),
              color: 'primary.main',
              '&::before': {
                content: '""',
                position: 'absolute',
                inset: '16px 18px auto',
                height: 20,
                borderTop: '2px solid',
                borderLeft: '2px solid',
                borderTopLeftRadius: '3px',
                transform: 'rotate(45deg)'
              },
              '&::after': {
                content: '""',
                position: 'absolute',
                inset: '24px 17px 13px',
                border: '2px solid',
                borderTop: 0,
                borderRadius: '0 0 5px 5px'
              }
            })}
          >
            <Box
              sx={{
                position: 'absolute',
                top: 29,
                left: 25,
                width: 6,
                height: 6,
                borderRadius: '50%',
                bgcolor: 'currentColor',
                '&::after': {
                  content: '""',
                  position: 'absolute',
                  inset: '4px 2px auto',
                  height: 5,
                  borderRadius: '1px',
                  bgcolor: 'currentColor'
                }
              }}
            />
          </Box>
          <Typography
            ref={headingRef}
            variant="h1"
            tabIndex={focusTitle ? -1 : undefined}
            sx={{ fontSize: { xs: '1.875rem', sm: '2.375rem' }, letterSpacing: '-0.025em' }}
          >
            {title}
          </Typography>
          <Typography color="text.secondary" sx={{ mt: 1.25, lineHeight: 1.6 }}>
            {description}
          </Typography>
        </Box>
        {children}
      </Stack>
    </AuthWrapper>
  );
}

PasswordRecoveryLayout.propTypes = {
  title: PropTypes.string.isRequired,
  description: PropTypes.string.isRequired,
  focusTitle: PropTypes.bool,
  children: PropTypes.node
};
