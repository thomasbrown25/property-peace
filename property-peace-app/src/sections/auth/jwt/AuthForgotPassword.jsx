import { useNavigate } from 'react-router-dom';

// material-ui
import { Alert } from '@mui/material';
import { Box } from '@mui/material';
import { Button } from '@mui/material';
import { FormHelperText } from '@mui/material';
import { InputAdornment } from '@mui/material';
import { OutlinedInput } from '@mui/material';
import { Stack } from '@mui/material';
import { Typography } from '@mui/material';

// third-party
import * as Yup from 'yup';
import { Formik } from 'formik';

// project imports
import { APP_AUTH, AuthProvider } from 'config';
import useAuth from 'hooks/useAuth';
import { MailOutlined } from '@ant-design/icons';
import { authFieldSx, authLabelSx, authPrimaryButtonSx } from './authFormStyles';

// ============================|| JWT - FORGOT PASSWORD ||============================ //

export default function AuthForgotPassword() {
  const navigate = useNavigate();

  const { isLoggedIn, resetPassword } = useAuth();

  const checkMailPath = isLoggedIn ? '/auth/check-mail' : APP_AUTH === AuthProvider.JWT ? '/check-mail' : '/jwt/check-mail?auth=jwt';

  return (
    <Formik
      initialValues={{ email: '' }}
      validationSchema={Yup.object({
        email: Yup.string().trim().email('Enter a valid email address.').max(255).required('Enter your email address.')
      })}
      onSubmit={async ({ email }, { setStatus }) => {
        setStatus(undefined);
        try {
          await resetPassword(email.trim());
          navigate(checkMailPath, { replace: true });
        } catch (error) {
          setStatus(
            error?.status === 429
              ? 'Too many reset requests. Please wait before trying again.'
              : 'We couldn’t request a password reset right now. Please try again in a moment.'
          );
        }
      }}
    >
      {({ errors, handleBlur, handleChange, handleSubmit, isSubmitting, status, touched, values }) => (
        <Stack component="form" noValidate onSubmit={handleSubmit} spacing={2}>
          <Box>
            <Typography component="label" htmlFor="email-forgot" variant="body2" sx={authLabelSx}>
              Email address
            </Typography>
            <OutlinedInput
              fullWidth
              required
              error={Boolean(touched.email && errors.email)}
              id="email-forgot"
              type="email"
              value={values.email}
              name="email"
              autoComplete="email"
              aria-describedby={touched.email && errors.email ? 'helper-text-email-forgot' : undefined}
              onBlur={handleBlur}
              onChange={handleChange}
              startAdornment={
                <InputAdornment position="start" disablePointerEvents>
                  <MailOutlined aria-hidden="true" style={{ fontSize: 17 }} />
                </InputAdornment>
              }
              sx={authFieldSx}
            />
            {touched.email && errors.email && (
              <FormHelperText error id="helper-text-email-forgot">
                {errors.email}
              </FormHelperText>
            )}
          </Box>
          {status && <Alert severity="error">{status}</Alert>}
          <Button
            disableElevation
            disabled={isSubmitting}
            fullWidth
            size="large"
            type="submit"
            variant="contained"
            sx={authPrimaryButtonSx}
          >
            {isSubmitting ? 'Sending…' : 'Send reset link'}
          </Button>
        </Stack>
      )}
    </Formik>
  );
}
