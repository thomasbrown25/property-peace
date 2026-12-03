import { Link as RouterLink } from 'react-router-dom';

// material-ui
import { Box } from '@mui/material';
import { Link } from '@mui/material';
import { Stack } from '@mui/material';
import { Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import { ArrowLeftOutlined, LockOutlined } from '@ant-design/icons';

// project imports
import { APP_AUTH, AuthProvider } from 'config';
import useAuth from 'hooks/useAuth';
import AuthWrapper from 'sections/auth/AuthWrapper';
import AuthForgotPassword from 'sections/auth/jwt/AuthForgotPassword';

// ================================|| JWT - FORGOT PASSWORD ||================================ //

export default function ForgotPassword() {
  const { isLoggedIn } = useAuth();
  const loginPath = isLoggedIn ? '/auth/login' : APP_AUTH === AuthProvider.JWT ? '/login' : '/jwt/login?auth=jwt';

  return (
    <AuthWrapper focused>
      <Stack spacing={3} sx={{ width: '100%', maxWidth: 440, mx: 'auto' }}>
        <Box>
          <Box
            aria-hidden="true"
            sx={(theme) => ({
              display: 'grid',
              placeItems: 'center',
              width: 52,
              height: 52,
              borderRadius: '14px',
              bgcolor: alpha(theme.palette.primary.main, 0.12),
              color: 'primary.main',
              fontSize: 24,
              mb: 2.5
            })}
          >
            <LockOutlined />
          </Box>
          <Typography variant="h1" sx={{ fontSize: { xs: '1.875rem', sm: '2.375rem' }, letterSpacing: '-0.025em' }}>
            Forgot your password?
          </Typography>
          <Typography color="text.secondary" sx={{ mt: 1.25, lineHeight: 1.6 }}>
            Enter the email address you use for Property Peace to request a password reset link.
          </Typography>
        </Box>
        <AuthForgotPassword />
        <Link
          component={RouterLink}
          to={loginPath}
          underline="hover"
          sx={{ display: 'inline-flex', alignItems: 'center', alignSelf: 'center', gap: 1, minHeight: 44, fontWeight: 600 }}
        >
          <ArrowLeftOutlined aria-hidden="true" />
          Back to sign in
        </Link>
      </Stack>
    </AuthWrapper>
  );
}
