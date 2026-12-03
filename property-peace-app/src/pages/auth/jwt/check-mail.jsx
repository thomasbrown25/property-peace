import { Link } from 'react-router-dom';

// material-ui
import { Button } from '@mui/material';
import { Box } from '@mui/material';
import { Stack } from '@mui/material';
import { Typography } from '@mui/material';

// project imports
import { APP_AUTH, AuthProvider } from 'config';
import useAuth from 'hooks/useAuth';
import AuthWrapper from 'sections/auth/AuthWrapper';
import { authPrimaryButtonSx } from 'sections/auth/jwt/authFormStyles';

// ================================|| JWT - CHECK MAIL ||================================ //

export default function CheckMail() {
  const { isLoggedIn } = useAuth();

  const loginPath = isLoggedIn ? '/auth/login' : APP_AUTH === AuthProvider.JWT ? '/login' : '/jwt/login?auth=jwt';

  return (
    <AuthWrapper focused>
      <Stack spacing={3} sx={{ width: '100%', maxWidth: 440, mx: 'auto' }}>
        <Box>
          <Typography variant="h1" sx={{ fontSize: { xs: '1.875rem', sm: '2.375rem' }, letterSpacing: '-0.025em' }}>
            Check your email
          </Typography>
          <Typography color="text.secondary" sx={{ mt: 1.25, lineHeight: 1.6 }}>
            If the address matches an account, you’ll receive a link to reset your password. Check your spam folder if the email doesn’t
            arrive.
          </Typography>
        </Box>
        <Button component={Link} to={loginPath} disableElevation fullWidth size="large" variant="contained" sx={authPrimaryButtonSx}>
          Back to sign in
        </Button>
      </Stack>
    </AuthWrapper>
  );
}
