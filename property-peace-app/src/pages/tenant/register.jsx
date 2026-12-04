import { Navigate, useParams } from 'react-router-dom';

// Legacy tenant invite links now follow the email-verified invitation flow.
export default function TenantRegister() {
  const { token } = useParams();
  return <Navigate to={`/tenant/invite/${token}`} replace />;
}
