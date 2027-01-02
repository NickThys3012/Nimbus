import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';

import { type OfpFormGroup } from '../../../../core/flight-preparations/flight-preparation-form';
import { FieldErrorPipe } from '../field-error.pipe';

/** Section 08 — operational flight plan reference fields. */
@Component({
  selector: 'Nimbus-ofp-section',
  imports: [ReactiveFormsModule, RouterLink, FieldErrorPipe],
  templateUrl: './ofp-section.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styleUrls: ['./ofp-section.css', '../section-fields.css'],
})
export class OfpSection {
  group = input.required<OfpFormGroup>();
  /**
   * Where operator name and PIC weight come from on a new flight (issue #60, profile mockup frame 3A): `filled` when they
   * were copied from the profile, `empty` when the profile has none yet, null for a saved flight (it keeps its snapshot).
   */
  profileHint = input<'filled' | 'empty' | null>(null);
}
