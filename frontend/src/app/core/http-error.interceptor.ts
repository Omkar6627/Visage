import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { MatSnackBar } from '@angular/material/snack-bar';
import { catchError, throwError } from 'rxjs';

/**
 * Global HTTP error interceptor.
 *
 * Fallback UX safety net: if a component forgets to handle an HTTP error
 * (or a subscription is torn down before the error reaches the handler),
 * this surfaces a snackbar so failures are never silent.
 *
 * Components that already show their own inline/snackbar errors still work —
 * errors are re-thrown so the component's handler runs first. The interceptor
 * only surfaces a toast for **unexpected** failures (network, 5xx).
 *
 * Per-request opt-out: set header `X-Skip-Error-Toast: 1` on the HttpRequest
 * when the caller wants to handle the error entirely on its own (e.g. probing
 * endpoints like license status where a 402 is expected).
 */
export const httpErrorInterceptor: HttpInterceptorFn = (req, next) => {
  const snack = inject(MatSnackBar);
  const skip  = req.headers.get('X-Skip-Error-Toast') === '1';

  // Strip the opt-out header before sending to the server
  const outgoing = skip
    ? req.clone({ headers: req.headers.delete('X-Skip-Error-Toast') })
    : req;

  return next(outgoing).pipe(
    catchError((err: unknown) => {
      if (!skip && err instanceof HttpErrorResponse) {
        // Only surface network/server errors here — 4xx validation errors are
        // almost always handled inline by the component (forms, activation, etc.)
        const isServerErr  = err.status === 0 || err.status >= 500;
        if (isServerErr) {
          const msg = err.status === 0
            ? 'Cannot reach the Visage backend. Is it running?'
            : `Server error (${err.status}). Check the backend logs.`;
          snack.open(msg, 'Dismiss', { duration: 5000 });
        }
      }
      return throwError(() => err);
    })
  );
};
