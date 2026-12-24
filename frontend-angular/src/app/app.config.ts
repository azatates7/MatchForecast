import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';

// Angular Router bilerek yok: adresi core/match-route yönetir. Router tanımadığı /match/<id> adresini "/" yapar.
export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners()
  ]
};
